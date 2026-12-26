using System.Collections.Generic;
using System.IO;
using System.Text;
using LantoChat.Shared;

namespace LantoChat.Client.Services;

/// <summary>
/// Клиентская очистка данных по команде сервера (cleanup_command) и по локальному расписанию
/// (fallback, когда сервер недоступен).
///
/// Правила:
/// • идемпотентность по command_id: повторная команда не чистит данные заново, но отчёт
///   досылается, если предыдущая попытка не дошла;
/// • отчёты, не отправленные из-за отсутствия соединения, хранятся на диске (pending.json)
///   и досылается при подключении;
/// • очистка никогда не трогает settings.json, auth.json, drafts\, updater и валидные
///   *.exe обновлений, не следует по симлинкам/джанкшенам и пропускает занятые файлы;
/// • локальный fallback: кэшированный cleanup_config_update (config.json) и расписание
///   "HH:mm" — очистка выполняется локально, отчёт уйдёт при следующем подключении.
/// </summary>
public sealed class LocalCleanupService
{
    /// <summary>Максимум записей в журнале команд (идемпотентность).</summary>
    private const int MaxHistory = 50;

    /// <summary>Максимум строк ошибок в отчёте (сервер дополнительно обрезает до 4 КБ).</summary>
    private const int MaxErrorLines = 20;

    private static readonly Lazy<LocalCleanupService> LazyInstance = new(() => new LocalCleanupService());

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, CleanupReportDto> _pending = new();
    private readonly List<string> _history = new();
    private WebSocketClient? _ws;
    private CleanupConfigUpdateDto _config = new();
    private string _lastLocalRunDate = "";
    private Task? _scheduleTask;

    /// <summary>Единственный экземпляр сервиса очистки.</summary>
    public static LocalCleanupService Instance => LazyInstance.Value;

    private LocalCleanupService() { }

    /// <summary>
    /// Инициализация: подключить WebSocket, загрузить состояние с диска и запустить
    /// локальный цикл расписания. Вызывается один раз при старте приложения.
    /// </summary>
    public void Init(WebSocketClient ws)
    {
        _ws = ws;
        LoadState();
        _scheduleTask ??= Task.Run(() => ScheduleLoopAsync(CancellationToken.None));
    }

    /// <summary>Обработать cleanup_command от сервера (очистка + отчёт).</summary>
    public async Task HandleCommandAsync(CleanupCommandDto command)
    {
        if (command is null || string.IsNullOrWhiteSpace(command.CommandId)) return;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Идемпотентность: команда уже выполнялась — чистку не повторяем.
            if (_history.Contains(command.CommandId))
            {
                // Досылка отчёта, если предыдущая отправка не дошла до сервера.
                if (_pending.TryGetValue(command.CommandId, out var oldReport))
                    await SendReportAsync(oldReport).ConfigureAwait(false);
                return;
            }

            var report = ExecuteCleanup(
                command.RetentionDays > 0 ? command.RetentionDays : _config.RetentionDays,
                command.Categories);
            report.CommandId = command.CommandId;

            _history.Add(command.CommandId);
            if (_history.Count > MaxHistory) _history.RemoveRange(0, _history.Count - MaxHistory);
            _pending[command.CommandId] = report;
            SaveState();

            if (await SendReportAsync(report).ConfigureAwait(false))
            {
                _pending.Remove(command.CommandId);
                SaveState();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"cleanup command failed: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Принять cleanup_config_update от сервера и закэшировать его на диске.</summary>
    public async Task UpdateConfigAsync(CleanupConfigUpdateDto config)
    {
        if (config is null) return;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _config = new CleanupConfigUpdateDto
            {
                RetentionDays = config.RetentionDays > 0 ? config.RetentionDays : 30,
                Categories = config.Categories?.Count > 0 ? config.Categories : new List<string>(CleanupCategories.All),
                Schedule = string.IsNullOrWhiteSpace(config.Schedule) ? "03:00" : config.Schedule,
                RunWhenClientConnects = config.RunWhenClientConnects
            };
            SaveState();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Дослать отчёты, не отправленные из-за отсутствия соединения (вызывается при подключении).</summary>
    public async Task FlushPendingAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_pending.Count == 0) return;
            var sent = new List<string>();
            foreach (var pair in _pending)
            {
                if (await SendReportAsync(pair.Value).ConfigureAwait(false))
                    sent.Add(pair.Key);
            }
            foreach (var key in sent) _pending.Remove(key);
            if (sent.Count > 0) SaveState();
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---------- Локальное расписание (fallback при недоступности сервера) ----------

    /// <summary>Цикл локального расписания: проверка наступления времени "HH:mm" каждые 30 с.</summary>
    private async Task ScheduleLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await RunScheduledOnceAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Ошибка локального расписания не должна рушить клиент.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Завершение приложения.
        }
    }

    /// <summary>Выполнить локальную очистку один раз в день в назначенное время.</summary>
    private async Task RunScheduledOnceAsync()
    {
        var schedule = _config.Schedule;
        if (string.IsNullOrWhiteSpace(schedule) || schedule.Length != 5 || schedule[2] != ':') return;
        if (!int.TryParse(schedule[..2], out var hour) || !int.TryParse(schedule[3..], out var minute)) return;

        var now = DateTime.Now;
        if (now.Hour != hour || now.Minute != minute) return;

        var today = now.ToString("yyyy-MM-dd");
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_lastLocalRunDate == today) return;
            _lastLocalRunDate = today;

            var commandId = $"local-{now:yyyyMMdd-HHmm}";
            if (_history.Contains(commandId)) return;

            var report = ExecuteCleanup(_config.RetentionDays, _config.Categories);
            report.CommandId = commandId;
            _history.Add(commandId);
            if (_history.Count > MaxHistory) _history.RemoveRange(0, _history.Count - MaxHistory);
            _pending[commandId] = report;
            SaveState();

            if (await SendReportAsync(report).ConfigureAwait(false))
            {
                _pending.Remove(commandId);
                SaveState();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---------- Выполнение очистки ----------

    /// <summary>
    /// Выполнить очистку указанных категорий. Файлы младше retention_days пропускаются
    /// (защита от активных передач и свежих данных), занятые и симлинки не трогаются.
    /// </summary>
    private CleanupReportDto ExecuteCleanup(int retentionDays, IEnumerable<string>? categories)
    {
        var deleted = new Dictionary<string, int>();
        var errors = new List<string>();
        long freed = 0;

        // Граница возраста: файлы, изменённые позже, считаются «молодыми» и не удаляются.
        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);

        foreach (var category in (categories ?? CleanupCategories.All).Distinct(StringComparer.Ordinal))
        {
            int count;
            long bytes;
            switch (category)
            {
                case CleanupCategories.MessageCache:
                    (bytes, count) = CleanDirectory(ClientPaths.MessageCache, cutoff, recursive: true, errors);
                    break;

                case CleanupCategories.EmojiHistory:
                    // История недавних эмодзи сбрасывается целиком — это словарь, а не «данные».
                    (bytes, count) = CleanSingleFile(LocalCachePaths.EmojiHistoryFile, errors);
                    break;

                case CleanupCategories.DownloadedFiles:
                    (bytes, count) = CleanDirectory(ClientPaths.Downloads, cutoff, recursive: true, errors);
                    break;

                case CleanupCategories.AttachmentCache:
                    (bytes, count) = CleanDirectory(ClientPaths.AttachmentCache, cutoff, recursive: true, errors);
                    break;

                case CleanupCategories.TempFiles:
                    (bytes, count) = CleanDirectory(ClientPaths.Temp, cutoff, recursive: true, errors);
                    break;

                case CleanupCategories.PartialUpdates:
                    // Незавершённые докачки: только *.part в корне updates\.
                    (bytes, count) = CleanDirectory(LocalCachePaths.UpdatesDir, cutoff, recursive: false,
                        errors, "*.part");
                    break;

                case CleanupCategories.ClientLogs:
                    (bytes, count) = CleanDirectory(ClientPaths.Logs, cutoff, recursive: false,
                        errors, "*.log");
                    break;

                default:
                    // Неизвестная категория игнорируется (совместимость с новыми версиями сервера).
                    continue;
            }

            deleted[category] = count;
            freed += bytes;
        }

        return new CleanupReportDto
        {
            CommandId = "",
            SessionId = _ws?.SessionId ?? "",
            ComputerName = MachineInfoProvider.ComputerName,
            ExecutedAt = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
            FreedBytes = freed,
            Deleted = deleted,
            Errors = TrimErrors(errors)
        };
    }

    /// <summary>Удалить один файл (категория emoji_history). Возвращает размер и факт удаления.</summary>
    private static (long Bytes, int Count) CleanSingleFile(string path, List<string> errors)
    {
        if (!File.Exists(path)) return (0, 0);
        if (LocalCachePaths.IsProtectedFile(path) || LocalCachePaths.IsReparsePoint(path)) return (0, 0);
        try
        {
            var length = new FileInfo(path).Length;
            File.Delete(path);
            return (length, 1);
        }
        catch (IOException)
        {
            // Файл занят — пропускаем без ошибки.
            return (0, 0);
        }
        catch (Exception ex)
        {
            errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            return (0, 0);
        }
    }

    /// <summary>
    /// Удалить файлы каталога старше cutoff (по LastWriteTimeUtc). Не заходит в симлинки
    /// и защищённые папки, пропускает занятые файлы.
    /// </summary>
    private static (long Bytes, int Count) CleanDirectory(string dir, DateTime cutoff, bool recursive,
        List<string> errors, string? searchPattern = null)
    {
        if (!Directory.Exists(dir)) return (0, 0);
        if (LocalCachePaths.IsProtectedDir(dir) || LocalCachePaths.IsReparsePoint(dir)) return (0, 0);

        long freed = 0;
        int count = 0;
        var pending = new Stack<string>();
        pending.Push(dir);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(current, searchPattern ?? "*"))
                {
                    if (LocalCachePaths.IsProtectedFile(file) || LocalCachePaths.IsReparsePoint(file)) continue;
                    try
                    {
                        var info = new FileInfo(file);
                        // Молодые файлы не трогаем: активные передачи и свежие данные.
                        if (info.LastWriteTimeUtc >= cutoff) continue;
                        // Размер читаем ДО удаления: после Delete доступ к Length бросает исключение.
                        var size = info.Length;
                        info.Delete();
                        freed += size;
                        count++;
                    }
                    catch (IOException)
                    {
                        // Файл занят (открытый лог, идущая передача) — пропускаем.
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
                    }
                }

                if (!recursive) continue;
                foreach (var sub in Directory.EnumerateDirectories(current))
                {
                    // Симлинки/джанкшены и защищённые папки не обходим.
                    if (LocalCachePaths.IsReparsePoint(sub) || LocalCachePaths.IsProtectedDir(sub)) continue;
                    pending.Push(sub);
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(current.TrimEnd(Path.DirectorySeparatorChar))}: {ex.Message}");
            }
        }

        return (freed, count);
    }

    /// <summary>Обрезка ошибок: не более 20 строк и не более 4 КБ суммарно (Protocol).</summary>
    private static List<string> TrimErrors(List<string> errors)
    {
        var result = new List<string>();
        var size = 0;
        foreach (var line in errors)
        {
            if (result.Count >= MaxErrorLines) break;
            var lineSize = Encoding.UTF8.GetByteCount(line) + 1;
            if (size + lineSize > Protocol.CleanupReportErrorsMaxBytes) break;
            result.Add(line);
            size += lineSize;
        }
        return result;
    }

    // ---------- Отправка отчёта ----------

    /// <summary>Отправить cleanup_report на сервер. true — сообщение ушло в открытый сокет.</summary>
    private async Task<bool> SendReportAsync(CleanupReportDto report)
    {
        var ws = _ws;
        if (ws is null) return false;
        var sent = await ws.SendAsync(new
        {
            type = WsMessageTypes.CleanupReport,
            report.CommandId,
            report.SessionId,
            report.ComputerName,
            report.ExecutedAt,
            report.FreedBytes,
            report.Deleted,
            report.Errors
        }).ConfigureAwait(false);
        if (sent)
        {
            System.Diagnostics.Debug.WriteLine(
                $"cleanup report sent: {report.CommandId} freed={report.FreedBytes}");
        }
        return sent;
    }

    // ---------- Хранение состояния ----------

    /// <summary>Загрузить кэш конфига, журнал команд и неотправленные отчёты с диска.</summary>
    private void LoadState()
    {
        try
        {
            if (File.Exists(LocalCachePaths.ConfigCacheFile))
            {
                var json = File.ReadAllText(LocalCachePaths.ConfigCacheFile);
                var cfg = JsonDefaults.Deserialize<CachedConfig>(json);
                if (cfg is not null)
                {
                    _config = new CleanupConfigUpdateDto
                    {
                        RetentionDays = cfg.RetentionDays > 0 ? cfg.RetentionDays : 30,
                        Categories = cfg.Categories?.Count > 0 ? cfg.Categories : new List<string>(CleanupCategories.All),
                        Schedule = string.IsNullOrWhiteSpace(cfg.Schedule) ? "03:00" : cfg.Schedule,
                        RunWhenClientConnects = cfg.RunWhenClientConnects
                    };
                    _lastLocalRunDate = cfg.LastLocalRunDate ?? "";
                }
            }
        }
        catch
        {
            // Повреждённый кэш — используем значения по умолчанию.
        }

        try
        {
            if (File.Exists(LocalCachePaths.HistoryFile))
            {
                var list = JsonDefaults.Deserialize<List<string>>(File.ReadAllText(LocalCachePaths.HistoryFile));
                if (list is not null) _history.AddRange(list);
            }
        }
        catch
        {
            // Журнал повреждён — считаем, что команд не было.
        }

        try
        {
            if (File.Exists(LocalCachePaths.PendingReportsFile))
            {
                var list = JsonDefaults.Deserialize<List<CleanupReportDto>>(File.ReadAllText(LocalCachePaths.PendingReportsFile));
                if (list is not null)
                {
                    foreach (var report in list)
                    {
                        if (!string.IsNullOrEmpty(report.CommandId)) _pending[report.CommandId] = report;
                    }
                }
            }
        }
        catch
        {
            // Неотправленные отчёты потеряны — повторная чистка безопасна (идемпотентна по age).
        }
    }

    /// <summary>Сохранить кэш конфига, журнал команд и неотправленные отчёты на диск (атомарно).</summary>
    private void SaveState()
    {
        try
        {
            Directory.CreateDirectory(LocalCachePaths.CleanupStateDir);

            WriteAtomic(LocalCachePaths.ConfigCacheFile, JsonDefaults.Serialize(new CachedConfig
            {
                RetentionDays = _config.RetentionDays,
                Categories = _config.Categories,
                Schedule = _config.Schedule,
                RunWhenClientConnects = _config.RunWhenClientConnects,
                LastLocalRunDate = _lastLocalRunDate
            }));

            WriteAtomic(LocalCachePaths.HistoryFile, JsonDefaults.Serialize(_history));

            WriteAtomic(LocalCachePaths.PendingReportsFile,
                JsonDefaults.Serialize(_pending.Values.ToList()));
        }
        catch
        {
            // Сбой сохранения состояния не критичен (отчёт можно сформировать заново).
        }
    }

    /// <summary>Атомарная запись файла: tmp → move(overwrite).</summary>
    private static void WriteAtomic(string path, string content)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, Encoding.UTF8);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Кэшированная конфигурация на диске (config.json).</summary>
    private sealed class CachedConfig
    {
        public int RetentionDays { get; set; } = 30;
        public List<string> Categories { get; set; } = new(CleanupCategories.All);
        public string Schedule { get; set; } = "03:00";
        public bool RunWhenClientConnects { get; set; } = true;
        public string? LastLocalRunDate { get; set; }
    }
}
