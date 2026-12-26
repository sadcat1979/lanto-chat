using System.Text;
using LantoChat.Server.Models;
using LantoChat.Server.Storage;
using LantoChat.Server.WebSockets;
using LantoChat.Shared;

namespace LantoChat.Server.Services;

/// <summary>
/// Запись о последней выданной команде клиентской очистки (хранится в server_settings как JSON).
/// </summary>
public sealed class ClientCleanupLastCommand
{
    public string CommandId { get; set; } = "";
    public string IssuedAt { get; set; } = "";
    public int RetentionDays { get; set; }
    public List<string> Categories { get; set; } = new();
    /// <summary>null — команда всем пользователям; иначе — одному пользователю.</summary>
    public long? UserId { get; set; }
    /// <summary>Команда выдана по расписанию.</summary>
    public bool Scheduled { get; set; }
    /// <summary>Сессии, которым команда была отправлена (включая досланные при подключении).</summary>
    public List<string> SessionIds { get; set; } = new();
}

/// <summary>
/// Серверная часть управления очисткой клиентских профилей:
/// — конфиг client_cleanup (чтение/изменение, сохранение в config.yaml, рассылка cleanup_config_update);
/// — выдача cleanup_command всем активным сессиям или сессиям одного пользователя (вручную и по расписанию);
/// — приём cleanup_report и сохранение в client_cleanup_reports (идемпотентно по command_id + session_id);
/// — при подключении сессии: cleanup_config_update и досылка пропущенной очистки по расписанию;
/// — сводка и отчёты для админ-панели.
/// </summary>
public sealed class ClientCleanupDispatchService : BackgroundService
{
    private const string LastCommandKey = "client_cleanup_last_command";
    private const string LastScheduledKey = "client_cleanup_last_scheduled";

    private readonly ClientCleanupSection _cfg;
    private readonly ServerConfig _config;
    private readonly ConfigFileRef _configFile;
    private readonly SessionService _sessions;
    private readonly UserRepository _users;
    private readonly ConnectionManager _connections;
    private readonly ClientCleanupRepository _reports;
    private readonly ServerSettingsRepository _settings;
    private readonly ILogger<ClientCleanupDispatchService> _logger;

    /// <summary>Сериализация выдачи команд и сохранения записи о последней команде.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ClientCleanupDispatchService(
        ClientCleanupSection cfg,
        ServerConfig config,
        ConfigFileRef configFile,
        SessionService sessions,
        UserRepository users,
        ConnectionManager connections,
        ClientCleanupRepository reports,
        ServerSettingsRepository settings,
        ILogger<ClientCleanupDispatchService> logger)
    {
        _cfg = cfg;
        _config = config;
        _configFile = configFile;
        _sessions = sessions;
        _users = users;
        _connections = connections;
        _reports = reports;
        _settings = settings;
        _logger = logger;
    }

    // ---------- Конфигурация ----------

    /// <summary>Текущая конфигурация клиентской очистки в виде DTO.</summary>
    public ClientCleanupConfigDto GetConfig() => new()
    {
        Enabled = _cfg.Enabled,
        RetentionDays = _cfg.RetentionDays,
        Categories = _cfg.Categories.ToList(),
        Schedule = _cfg.Schedule,
        RunWhenClientConnects = _cfg.RunWhenClientConnects
    };

    /// <summary>
    /// Изменить конфигурацию: валидация, применение в памяти, сохранение в config.yaml
    /// и рассылка cleanup_config_update всем активным сессиям.
    /// </summary>
    public async Task<(ClientCleanupConfigDto? Config, string? Error)> UpdateConfigAsync(ClientCleanupConfigDto request, CancellationToken ct = default)
    {
        if (request.RetentionDays is < 1 or > 3650) return (null, ErrorKeys.ValidationFailed);
        if (!TryParseSchedule(request.Schedule, out _, out _)) return (null, ErrorKeys.ValidationFailed);

        // Оставляем только известные категории в каноническом порядке.
        var requested = new HashSet<string>(request.Categories ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        var categories = CleanupCategories.All.Where(requested.Contains).ToList();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _cfg.Enabled = request.Enabled;
            _cfg.RetentionDays = request.RetentionDays;
            _cfg.Schedule = request.Schedule!.Trim();
            _cfg.RunWhenClientConnects = request.RunWhenClientConnects;
            _cfg.Categories.SetFromList(categories);

            ConfigLoader.Save(_configFile.Path, _config);
        }
        finally
        {
            _gate.Release();
        }

        var config = GetConfig();
        await _connections.BroadcastAsync(JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.CleanupConfigUpdate,
            retentionDays = config.RetentionDays,
            categories = config.Categories,
            schedule = config.Schedule,
            runWhenClientConnects = config.RunWhenClientConnects
        })).ConfigureAwait(false);

        _logger.LogInformation("Конфигурация клиентской очистки обновлена: срок {Days} дн., расписание {Schedule}, категорий {Count}",
            config.RetentionDays, config.Schedule, config.Categories.Count);
        return (config, null);
    }

    // ---------- Выдача команд ----------

    /// <summary>Выдать cleanup_command всем активным сессиям (ручной запуск из админ-панели).</summary>
    public Task<(ClientCleanupCommandStatusDto? Status, string? Error)> RunAllAsync(CancellationToken ct = default) =>
        SendCommandAsync(userId: null, scheduled: false, ct);

    /// <summary>Выдать cleanup_command всем активным сессиям одного пользователя.</summary>
    public Task<(ClientCleanupCommandStatusDto? Status, string? Error)> RunForUserAsync(long userId, CancellationToken ct = default) =>
        SendCommandAsync(userId, scheduled: false, ct);

    /// <summary>Сформировать команду, разослать её сессиям и запомнить для сводки/досылки.</summary>
    private async Task<(ClientCleanupCommandStatusDto? Status, string? Error)> SendCommandAsync(long? userId, bool scheduled, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var sessions = await _sessions.GetActiveSessionsAsync(userId, ct).ConfigureAwait(false);
            // По расписанию команда запоминается даже без активных сессий — её дослать при подключении.
            if (sessions.Count == 0 && !scheduled) return (null, ErrorKeys.NoActiveSessions);

            var record = new ClientCleanupLastCommand
            {
                CommandId = scheduled
                    ? "sched-" + DateTime.Now.ToString("yyyyMMdd-HHmm")
                    : "cmd-" + Guid.NewGuid().ToString("N")[..12],
                IssuedAt = TimeUtil.NowIso(),
                RetentionDays = _cfg.RetentionDays,
                Categories = _cfg.Categories.ToList(),
                UserId = userId,
                Scheduled = scheduled
            };

            var payload = BuildCommandPayload(record);
            foreach (var session in sessions)
            {
                var connection = _connections.FindBySessionId(session.Id);
                if (connection is null) continue;
                if (await connection.TrySendAsync(payload).ConfigureAwait(false))
                    record.SessionIds.Add(session.Id);
            }

            var json = JsonDefaults.Serialize(record);
            await _settings.SetAsync(LastCommandKey, json, ct).ConfigureAwait(false);
            if (scheduled) await _settings.SetAsync(LastScheduledKey, json, ct).ConfigureAwait(false);

            _logger.LogInformation("Команда клиентской очистки {CommandId} ({Kind}) отправлена {Sent} из {Total} активных сессий",
                record.CommandId, scheduled ? "по расписанию" : "вручную", record.SessionIds.Count, sessions.Count);

            var status = await BuildCommandStatusAsync(record, ct).ConfigureAwait(false);
            return (status, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Рассылка cleanup_command по расписанию (client_cleanup.schedule).</summary>
    private async Task RunScheduledAsync(CancellationToken ct)
    {
        if (!_cfg.Enabled)
        {
            _logger.LogInformation("Клиентская очистка отключена в конфигурации — пропуск запуска по расписанию");
            return;
        }
        await SendCommandAsync(userId: null, scheduled: true, ct).ConfigureAwait(false);
    }

    // ---------- Подключение сессии и отчёты ----------

    /// <summary>
    /// Вызывается после успешного подключения WebSocket (после welcome):
    /// отправляет cleanup_config_update и, если включено, досылает пропущенную очистку по расписанию.
    /// </summary>
    public async Task OnSessionConnectedAsync(ClientConnection connection, CancellationToken ct = default)
    {
        var config = GetConfig();
        await connection.TrySendAsync(JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.CleanupConfigUpdate,
            retentionDays = config.RetentionDays,
            categories = config.Categories,
            schedule = config.Schedule,
            runWhenClientConnects = config.RunWhenClientConnects
        })).ConfigureAwait(false);

        if (!_cfg.Enabled || !_cfg.RunWhenClientConnects || string.IsNullOrEmpty(connection.SessionId)) return;

        var json = await _settings.GetAsync(LastScheduledKey, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(json)) return;

        ClientCleanupLastCommand? record;
        try { record = JsonDefaults.Deserialize<ClientCleanupLastCommand>(json); }
        catch { return; }
        if (record is null) return;

        // Идемпотентность: если эта сессия уже отчиталась по этой команде — не досылаем.
        if (await _reports.GetByCommandAndSessionAsync(record.CommandId, connection.SessionId, ct).ConfigureAwait(false) is not null)
            return;

        if (await connection.TrySendAsync(BuildCommandPayload(record)).ConfigureAwait(false))
        {
            // Учитываем сессию в сводке по этой команде.
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!record.SessionIds.Contains(connection.SessionId))
                {
                    record.SessionIds.Add(connection.SessionId);
                    var updated = JsonDefaults.Serialize(record);
                    await _settings.SetAsync(LastScheduledKey, updated, ct).ConfigureAwait(false);

                    var lastJson = await _settings.GetAsync(LastCommandKey, ct).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(lastJson))
                    {
                        try
                        {
                            var last = JsonDefaults.Deserialize<ClientCleanupLastCommand>(lastJson);
                            if (last is not null && last.CommandId == record.CommandId)
                                await _settings.SetAsync(LastCommandKey, updated, ct).ConfigureAwait(false);
                        }
                        catch { /* повреждённая запись не мешает досылке */ }
                    }
                }
            }
            finally
            {
                _gate.Release();
            }

            _logger.LogInformation("Сессии {SessionId} дослана пропущенная команда очистки {CommandId}",
                connection.SessionId, record.CommandId);
        }
    }

    /// <summary>Принять cleanup_report от клиента и сохранить (идемпотентно по command_id + session_id).</summary>
    public async Task HandleReportAsync(ClientConnection connection, CleanupReportDto report, CancellationToken ct = default)
    {
        var sessionId = connection.SessionId;
        if (string.IsNullOrEmpty(sessionId)) return;

        var commandId = (report.CommandId ?? "").Trim();
        if (commandId.Length == 0 || commandId.Length > 128) return;

        var session = await _sessions.GetByIdAsync(sessionId, ct).ConfigureAwait(false);

        // Время выполнения: строка из отчёта, но не длиннее 40 символов; иначе — текущее время.
        var executedAt = string.IsNullOrWhiteSpace(report.ExecutedAt) || report.ExecutedAt.Length > 40
            ? TimeUtil.NowIso()
            : report.ExecutedAt.Trim();

        var deleted = new Dictionary<string, int>();
        foreach (var pair in report.Deleted ?? new Dictionary<string, int>())
        {
            if (pair.Key.Length is > 0 and <= 64) deleted[pair.Key] = Math.Max(0, pair.Value);
        }

        var errors = TrimErrors(report.Errors);
        var computerName = session?.ComputerName ?? Clip(report.ComputerName, 128);

        await _reports.UpsertReportAsync(new ClientCleanupReportRow
        {
            CommandId = commandId,
            UserId = connection.UserId,
            SessionId = sessionId,
            ComputerName = computerName,
            ExecutedAt = executedAt,
            FreedBytes = Math.Max(0, report.FreedBytes),
            DeletedJson = JsonDefaults.Serialize(deleted),
            ErrorsJson = JsonDefaults.Serialize(errors),
            ReceivedAt = TimeUtil.NowIso()
        }, ct).ConfigureAwait(false);

        await _sessions.SetLastCleanupAsync(sessionId, executedAt, ct).ConfigureAwait(false);

        _logger.LogInformation("Отчёт клиентской очистки: команда {CommandId}, сессия {SessionId}, машина {Computer}, освобождено {Bytes} байт",
            commandId, sessionId, computerName ?? "?", Math.Max(0, report.FreedBytes));
    }

    // ---------- Сводка и отчёты для админ-панели ----------

    /// <summary>Состояние: конфиг, следующее расписание и статус последней команды по сессиям.</summary>
    public async Task<ClientCleanupStatusDto> GetStatusAsync(CancellationToken ct = default)
    {
        var status = new ClientCleanupStatusDto
        {
            Config = GetConfig(),
            NextRunAt = ServerCleanupService.NextRun(DateTime.Now, _cfg.Schedule).ToString("yyyy-MM-ddTHH:mm:ss")
        };

        var lastJson = await _settings.GetAsync(LastCommandKey, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(lastJson))
        {
            try
            {
                var record = JsonDefaults.Deserialize<ClientCleanupLastCommand>(lastJson);
                if (record is not null) status.LastCommand = await BuildCommandStatusAsync(record, ct).ConfigureAwait(false);
            }
            catch
            {
                // Повреждённая запись не критична — покажем без последней команды.
            }
        }
        return status;
    }

    /// <summary>Таблица отчётов по машинам (последние отчёты; при необходимости — по команде).</summary>
    public async Task<List<ClientCleanupReportViewDto>> GetReportsAsync(string? commandId, int limit, CancellationToken ct = default)
    {
        var rows = await _reports.GetReportsAsync(string.IsNullOrWhiteSpace(commandId) ? null : commandId.Trim(), limit, ct).ConfigureAwait(false);
        return rows.Select(ToView).ToList();
    }

    /// <summary>Статус команды: какие сессии отчитались, какие ещё нет.</summary>
    private async Task<ClientCleanupCommandStatusDto> BuildCommandStatusAsync(ClientCleanupLastCommand record, CancellationToken ct)
    {
        var reports = new Dictionary<string, ClientCleanupReportRow>(StringComparer.Ordinal);
        foreach (var r in await _reports.GetByCommandAsync(record.CommandId, ct).ConfigureAwait(false))
        {
            if (!string.IsNullOrEmpty(r.SessionId)) reports[r.SessionId] = r;
        }

        var status = new ClientCleanupCommandStatusDto
        {
            CommandId = record.CommandId,
            IssuedAt = record.IssuedAt,
            RetentionDays = record.RetentionDays,
            Categories = record.Categories,
            UserId = record.UserId,
            Scheduled = record.Scheduled
        };

        foreach (var sessionId in record.SessionIds.Distinct())
        {
            var session = await _sessions.GetByIdAsync(sessionId, ct).ConfigureAwait(false);
            var user = session is null ? null : await _users.GetByIdAsync(session.UserId, ct).ConfigureAwait(false);
            reports.TryGetValue(sessionId, out var report);

            status.Sessions.Add(new ClientCleanupSessionStatusDto
            {
                SessionId = sessionId,
                UserId = session?.UserId ?? report?.UserId ?? 0,
                Username = user?.Username ?? report?.Username,
                ComputerName = session?.ComputerName ?? report?.ComputerName,
                IpAddress = session?.IpAddress,
                ConnectedAt = session?.ConnectedAt,
                Reported = report is not null,
                ExecutedAt = report?.ExecutedAt,
                FreedBytes = report?.FreedBytes,
                Deleted = report is null ? null : ParseDeleted(report.DeletedJson),
                Errors = report is null ? null : ParseErrors(report.ErrorsJson)
            });
        }

        status.TotalSessions = status.Sessions.Count;
        status.ReportedSessions = status.Sessions.Count(s => s.Reported);
        status.PendingSessions = status.TotalSessions - status.ReportedSessions;
        return status;
    }

    /// <summary>Сформировать WS-полезную нагрузку cleanup_command (поля верхнего уровня).</summary>
    private static string BuildCommandPayload(ClientCleanupLastCommand record) => JsonDefaults.Serialize(new
    {
        type = WsMessageTypes.CleanupCommand,
        commandId = record.CommandId,
        retentionDays = record.RetentionDays,
        categories = record.Categories,
        issuedAt = record.IssuedAt
    });

    private static ClientCleanupReportViewDto ToView(ClientCleanupReportRow row) => new()
    {
        Id = row.Id,
        CommandId = row.CommandId,
        UserId = row.UserId,
        Username = row.Username,
        SessionId = row.SessionId,
        ComputerName = row.ComputerName,
        ExecutedAt = row.ExecutedAt,
        ReceivedAt = row.ReceivedAt,
        FreedBytes = row.FreedBytes,
        Deleted = ParseDeleted(row.DeletedJson),
        Errors = ParseErrors(row.ErrorsJson)
    };

    private static Dictionary<string, int> ParseDeleted(string? json)
    {
        if (string.IsNullOrEmpty(json)) return new Dictionary<string, int>();
        try { return JsonDefaults.Deserialize<Dictionary<string, int>>(json) ?? new Dictionary<string, int>(); }
        catch { return new Dictionary<string, int>(); }
    }

    private static List<string> ParseErrors(string? json)
    {
        if (string.IsNullOrEmpty(json)) return new List<string>();
        try { return JsonDefaults.Deserialize<List<string>>(json) ?? new List<string>(); }
        catch { return new List<string>(); }
    }

    /// <summary>Ограничить список ошибок отчёта: не более 20 строк, каждая до 512 символов, суммарно до 4 КБ JSON.</summary>
    private static List<string> TrimErrors(List<string>? errors)
    {
        var result = new List<string>();
        if (errors is null) return result;

        foreach (var raw in errors)
        {
            if (result.Count >= 20) break;
            var text = raw ?? "";
            if (text.Length > 512) text = text[..512];

            var trial = new List<string>(result) { text };
            var size = Encoding.UTF8.GetByteCount(JsonDefaults.Serialize(trial));
            if (size > Protocol.CleanupReportErrorsMaxBytes) break;
            result.Add(text);
        }
        return result;
    }

    private static string? Clip(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > max ? trimmed[..max] : trimmed;
    }

    /// <summary>Проверить время "HH:mm".</summary>
    private static bool TryParseSchedule(string? schedule, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;
        if (string.IsNullOrWhiteSpace(schedule)) return false;
        var parts = schedule.Trim().Split(':');
        return parts.Length == 2
               && int.TryParse(parts[0], out hour) && hour is >= 0 and < 24
               && int.TryParse(parts[1], out minute) && minute is >= 0 and < 60;
    }

    /// <summary>Ежедневный запуск в client_cleanup.schedule (локальное время сервера).</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = ServerCleanupService.NextRun(DateTime.Now, _cfg.Schedule) - DateTime.Now;
            if (delay < TimeSpan.FromSeconds(1)) delay = TimeSpan.FromSeconds(1);

            try
            {
                await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await RunScheduledAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Ошибка рассылки клиентской очистки по расписанию");
            }
        }
    }
}
