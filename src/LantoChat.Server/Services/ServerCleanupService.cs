using LantoChat.Server.Models;
using LantoChat.Server.Storage;
using LantoChat.Shared;

namespace LantoChat.Server.Services;

/// <summary>
/// Серверная автоочистка: ежедневно в время из cleanup.schedule (локальное время сервера)
/// мягко удаляет сообщения старше cleanup.retention_days, чистит их статусы и реакции,
/// удаляет вложения без живых сообщений и файлы-сироты на диске.
/// Может быть запущена вручную администратором (POST /api/admin/cleanup/server/run).
/// </summary>
public sealed class ServerCleanupService : BackgroundService
{
    private const string LastRunSettingKey = "cleanup_last_run";

    /// <summary>Ключ переопределения срока хранения (server_settings): задаётся администратором, 0 — ничего не удалять.</summary>
    private const string RetentionDaysSettingKey = "cleanup_retention_days";

    private readonly CleanupSection _cleanup;
    private readonly CleanupRepository _repo;
    private readonly ServerSettingsRepository _settings;
    private readonly string _filesRoot;
    private readonly ILogger<ServerCleanupService> _logger;

    /// <summary>Защита от одновременного запуска (расписание и ручной запуск).</summary>
    private readonly SemaphoreSlim _runGate = new(1, 1);

    public ServerCleanupService(
        CleanupSection cleanup,
        CleanupRepository repo,
        ServerSettingsRepository settings,
        FilesSection files,
        ServerPaths paths,
        ILogger<ServerCleanupService> logger)
    {
        _cleanup = cleanup;
        _repo = repo;
        _settings = settings;
        _logger = logger;

        _filesRoot = Path.GetFullPath(Path.IsPathRooted(files.StoragePath)
            ? files.StoragePath
            : Path.Combine(paths.RootDir, files.StoragePath));
    }

    /// <summary>Цикл по расписанию: спим до ближайшего времени запуска и выполняем очистку.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = NextRun(DateTime.Now, _cleanup.Schedule) - DateTime.Now;
            if (delay < TimeSpan.FromSeconds(1)) delay = TimeSpan.FromSeconds(1);

            try
            {
                await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (!_cleanup.Enabled)
            {
                _logger.LogInformation("Серверная автоочистка отключена в конфигурации — пропуск запуска");
                continue;
            }

            try
            {
                await RunAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Ошибка серверной автоочистки");
            }
        }
    }

    /// <summary>Эффектный срок хранения: переопределение из server_settings, иначе значение из config.yaml.</summary>
    public async Task<int> GetEffectiveRetentionDaysAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync(RetentionDaysSettingKey, ct).ConfigureAwait(false);
        if (int.TryParse(raw, out var days) && days >= 0) return days;
        return _cleanup.RetentionDays;
    }

    /// <summary>Сохранить срок хранения из админ-панели: 0 — данные не удаляются.</summary>
    public async Task SetRetentionDaysAsync(int days, CancellationToken ct = default)
    {
        days = Math.Clamp(days, 0, 3650);
        await _settings.SetAsync(RetentionDaysSettingKey, days.ToString(), ct).ConfigureAwait(false);
        _logger.LogInformation("Срок хранения серверных данных изменён: {Days} дн.", days);
    }

    /// <summary>Выполнить очистку сейчас (по расписанию или вручную из админ-панели).</summary>
    public async Task<ServerCleanupResultDto> RunAsync(CancellationToken ct = default)
    {
        await _runGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTime.UtcNow;
            var retentionDays = await GetEffectiveRetentionDaysAsync(ct).ConfigureAwait(false);
            var result = new ServerCleanupResultDto
            {
                ExecutedAt = TimeUtil.ToIso(now),
                RetentionDays = retentionDays
            };

            // Срок хранения не ограничен (0) — ничего не удаляем.
            if (retentionDays <= 0)
            {
                await _settings.SetAsync(LastRunSettingKey, JsonDefaults.Serialize(result), ct).ConfigureAwait(false);
                _logger.LogInformation("Серверная автоочистка пропущена: срок хранения не ограничен (0 дней)");
                return result;
            }

            var cutoff = TimeUtil.ToIso(now.AddDays(-retentionDays));

            // 1. Мягкое удаление старых сообщений и чистка связанных статусов/реакций.
            result.MessagesDeleted = await _repo.SoftDeleteMessagesOlderThanAsync(cutoff, result.ExecutedAt, ct).ConfigureAwait(false);
            result.ReceiptsPurged = await _repo.PurgeReceiptsOfDeletedAsync(ct).ConfigureAwait(false);
            result.ReactionsPurged = await _repo.PurgeReactionsOfDeletedAsync(ct).ConfigureAwait(false);

            // 2. Вложения без живых сообщений, старше срока хранения.
            result.AttachmentsDeleted = await _repo.DeleteExpiredAttachmentsAsync(cutoff, ct).ConfigureAwait(false);

            // 3. Файлы-сироты на диске (на них не ссылается ни одно вложение в БД).
            if (_cleanup.CleanupOrphanFiles)
            {
                var referenced = await _repo.GetReferencedStoredPathsAsync(ct).ConfigureAwait(false);
                (result.FilesDeleted, result.BytesFreed) = CleanupOrphanFiles(referenced, ct);
            }

            await _settings.SetAsync(LastRunSettingKey, JsonDefaults.Serialize(result), ct).ConfigureAwait(false);

            _logger.LogInformation(
                "Серверная автоочистка завершена: сообщений удалено {Messages}, статусов {Receipts}, реакций {Reactions}, вложений {Attachments}, файлов {Files} ({Bytes} байт)",
                result.MessagesDeleted, result.ReceiptsPurged, result.ReactionsPurged,
                result.AttachmentsDeleted, result.FilesDeleted, result.BytesFreed);
            return result;
        }
        finally
        {
            _runGate.Release();
        }
    }

    /// <summary>Текущее состояние автоочистки для админ-панели.</summary>
    public async Task<ServerCleanupStatusDto> GetStatusAsync(CancellationToken ct = default)
    {
        var retentionDays = await GetEffectiveRetentionDaysAsync(ct).ConfigureAwait(false);
        var unlimited = retentionDays <= 0;

        var status = new ServerCleanupStatusDto
        {
            Enabled = _cleanup.Enabled,
            Schedule = _cleanup.Schedule,
            RetentionDays = retentionDays,
            CleanupOrphanFiles = _cleanup.CleanupOrphanFiles,
            // При неограниченном хранении (0) планируемого запуска и ожидаемых удалений нет.
            NextRunAt = unlimited ? null : NextRun(DateTime.Now, _cleanup.Schedule).ToString("yyyy-MM-ddTHH:mm:ss"),
            PendingMessages = unlimited ? 0 : await _repo.CountMessagesOlderThanAsync(
                TimeUtil.ToIso(DateTime.UtcNow.AddDays(-retentionDays)), ct).ConfigureAwait(false),
            PendingAttachments = unlimited ? 0 : await _repo.CountExpiredAttachmentsAsync(
                TimeUtil.ToIso(DateTime.UtcNow.AddDays(-retentionDays)), ct).ConfigureAwait(false)
        };

        var lastRunJson = await _settings.GetAsync(LastRunSettingKey, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(lastRunJson))
        {
            try { status.LastRun = JsonDefaults.Deserialize<ServerCleanupResultDto>(lastRunJson); }
            catch { /* повреждённое значение не критично — покажем без последнего запуска */ }
        }
        return status;
    }

    /// <summary>Ближайшее время запуска (локальное): сегодня в HH:mm, если ещё не прошло, иначе завтра.</summary>
    public static DateTime NextRun(DateTime now, string? schedule)
    {
        var (hour, minute) = ParseSchedule(schedule);
        var candidate = new DateTime(now.Year, now.Month, now.Day, hour, minute, 0, now.Kind);
        if (candidate <= now) candidate = candidate.AddDays(1);
        return candidate;
    }

    /// <summary>Разбор "HH:mm"; при некорректном значении — 22:00.</summary>
    private static (int Hour, int Minute) ParseSchedule(string? schedule)
    {
        if (!string.IsNullOrWhiteSpace(schedule))
        {
            var parts = schedule.Trim().Split(':');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], out var h) && h is >= 0 and < 24 &&
                int.TryParse(parts[1], out var m) && m is >= 0 and < 60)
            {
                return (h, m);
            }
        }
        return (22, 0);
    }

    /// <summary>
    /// Удалить с диска файлы вложений, не указанные в referenced.
    /// Обход: data/files/{xx}/{sha256}; каталог uploads и символические ссылки/джункшены пропускаются.
    /// </summary>
    private (int FilesDeleted, long BytesFreed) CleanupOrphanFiles(HashSet<string> referenced, CancellationToken ct)
    {
        var filesDeleted = 0;
        long bytesFreed = 0;

        if (!Directory.Exists(_filesRoot)) return (0, 0);

        foreach (var dir in Directory.EnumerateDirectories(_filesRoot))
        {
            ct.ThrowIfCancellationRequested();
            var dirInfo = new DirectoryInfo(dir);
            // Пропускаем каталог незавершённых загрузок и любые ссылки (симлинки/джункшены).
            if (string.Equals(dirInfo.Name, "uploads", StringComparison.OrdinalIgnoreCase)) continue;
            if (dirInfo.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;

            foreach (var file in Directory.EnumerateFiles(dir))
            {
                ct.ThrowIfCancellationRequested();
                var fileInfo = new FileInfo(file);
                if (fileInfo.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;

                var storedPath = $"{dirInfo.Name}/{fileInfo.Name}";
                if (referenced.Contains(storedPath)) continue;

                try
                {
                    var size = fileInfo.Length;
                    fileInfo.Delete();
                    filesDeleted++;
                    bytesFreed += size;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Не удалось удалить файл-сироту {File}", file);
                }
            }
        }

        return (filesDeleted, bytesFreed);
    }
}
