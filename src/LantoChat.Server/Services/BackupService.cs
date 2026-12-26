using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Dapper;
using LantoChat.Server.Models;
using LantoChat.Server.Storage;
using LantoChat.Shared;

namespace LantoChat.Server.Services;

/// <summary>Манифест ZIP-архива экспорта.</summary>
public sealed class ExportManifest
{
    public int FormatVersion { get; set; } = 1;
    public string ExportedAt { get; set; } = "";
    /// <summary>Количество строк по таблицам.</summary>
    public Dictionary<string, int> Tables { get; set; } = new();
    /// <summary>Количество файлов вложений в архиве.</summary>
    public int Files { get; set; }
}

/// <summary>Содержимое database.json архива экспорта.</summary>
public sealed class ExportData
{
    public int FormatVersion { get; set; } = 1;
    public string ExportedAt { get; set; } = "";
    /// <summary>Таблица → список строк (имя колонки → значение).</summary>
    public Dictionary<string, List<Dictionary<string, object?>>> Tables { get; set; } = new();
}

/// <summary>
/// Экспорт и импорт данных сервера в ZIP:
/// manifest.json (сводка), database.json (все таблицы, включая sessions и client_cleanup_reports),
/// files/{stored_path} (файлы вложений).
/// Импорт полностью заменяет данные в одной транзакции; имена таблиц и колонок — только из белого списка/схемы.
/// </summary>
public sealed class BackupService
{
    /// <summary>Таблицы в порядке, безопасном для вставки с учётом внешних ключей.</summary>
    public static readonly string[] Tables =
    {
        "users", "groups", "group_members", "attachments", "messages",
        "message_receipts", "reactions", "sessions", "client_cleanup_reports",
        "server_settings", "tokens"
    };

    private readonly Database _db;
    private readonly FilesSection _files;
    private readonly ServerPaths _paths;
    private readonly SessionService _sessions;
    private readonly ILogger<BackupService> _logger;

    private readonly string _filesRoot;

    public BackupService(Database db, FilesSection files, ServerPaths paths, SessionService sessions, ILogger<BackupService> logger)
    {
        _db = db;
        _files = files;
        _paths = paths;
        _sessions = sessions;
        _logger = logger;
        _filesRoot = Path.GetFullPath(Path.IsPathRooted(files.StoragePath)
            ? files.StoragePath
            : Path.Combine(paths.RootDir, files.StoragePath));
    }

    // ---------- Экспорт ----------

    /// <summary>Создать ZIP-архив во временном каталоге и вернуть путь к нему (вызывающий удаляет файл).</summary>
    public async Task<string> CreateExportFileAsync(CancellationToken ct = default)
    {
        var exportedAt = TimeUtil.NowIso();

        // 1. Снимок всех таблиц в память (метаданные чата; тяжёлые файлы идут в архив потоково).
        var tables = new Dictionary<string, List<Dictionary<string, object?>>>();
        await using (var conn = await _db.OpenAsync(ct).ConfigureAwait(false))
        {
            foreach (var table in Tables)
            {
                var rows = await conn.QueryAsync(new CommandDefinition($"SELECT * FROM \"{table}\"", cancellationToken: ct)).ConfigureAwait(false);
                var list = new List<Dictionary<string, object?>>();
                foreach (IDictionary<string, object> row in rows)
                {
                    var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
                    foreach (var pair in row) copy[pair.Key] = pair.Value;
                    list.Add(copy);
                }
                tables[table] = list;
            }
        }

        // 2. Файлы вложений, существующие на диске.
        var files = new List<(string StoredPath, string FullPath)>();
        foreach (var row in tables["attachments"])
        {
            if (!row.TryGetValue("stored_path", out var storedObj) || storedObj is not string stored || stored.Length == 0) continue;
            var full = ResolveStoredPath(stored);
            if (full is not null && File.Exists(full)) files.Add((stored, full));
        }

        var manifest = new ExportManifest
        {
            FormatVersion = 1,
            ExportedAt = exportedAt,
            Tables = tables.ToDictionary(t => t.Key, t => t.Value.Count),
            Files = files.Count
        };
        var data = new ExportData { FormatVersion = 1, ExportedAt = exportedAt, Tables = tables };

        // 3. Сборка ZIP: database.json + manifest.json + файлы (без пересжатия — файлы уже могут быть сжаты).
        var zipPath = Path.Combine(Path.GetTempPath(), $"lantochat-export-{Guid.NewGuid():N}.zip");
        await using (var fs = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
        {
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: true);
            await WriteEntryAsync(zip, "manifest.json", JsonDefaults.Serialize(manifest), ct).ConfigureAwait(false);
            await WriteEntryAsync(zip, "database.json", JsonDefaults.Serialize(data), ct).ConfigureAwait(false);

            foreach (var (storedPath, fullPath) in files)
            {
                ct.ThrowIfCancellationRequested();
                // Имя в архиве — "files/{xx}/{sha256}" (прямые слэши, как stored_path в БД).
                zip.CreateEntryFromFile(fullPath, "files/" + storedPath, CompressionLevel.NoCompression);
            }
        }

        _logger.LogInformation("Экспорт данных: таблиц {Tables}, файлов {Files}, архив {Size} байт",
            tables.Count, files.Count, new FileInfo(zipPath).Length);
        return zipPath;
    }

    private static async Task WriteEntryAsync(ZipArchive zip, string name, string content, CancellationToken ct)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        await using var stream = entry.Open();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(content), ct).ConfigureAwait(false);
    }

    // ---------- Импорт ----------

    /// <summary>
    /// Импортировать ZIP-архив экспорта: восстановить файлы вложений и полностью заменить данные в БД.
    /// </summary>
    public async Task<(ImportResultDto? Result, string? Error)> ImportAsync(Stream zipStream, CancellationToken ct = default)
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"lantochat-import-{Guid.NewGuid():N}.zip");
        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                await zipStream.CopyToAsync(fs, ct).ConfigureAwait(false);
            }

            ZipArchive zip;
            try { zip = ZipFile.OpenRead(tempPath); }
            catch (InvalidDataException) { return (null, ErrorKeys.ValidationFailed); }

            using (zip)
            {
                var manifestEntry = zip.GetEntry("manifest.json");
                var dataEntry = zip.GetEntry("database.json");
                if (manifestEntry is null || dataEntry is null) return (null, ErrorKeys.ValidationFailed);

                ExportManifest? manifest;
                ExportData? data;
                try
                {
                    manifest = JsonSerializer.Deserialize<ExportManifest>(ReadEntryText(manifestEntry), JsonDefaults.Options);
                    data = JsonDefaults.Deserialize<ExportData>(ReadEntryText(dataEntry));
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException)
                {
                    return (null, ErrorKeys.ValidationFailed);
                }

                if (manifest is null || manifest.FormatVersion != 1 || data?.Tables is null) return (null, ErrorKeys.ValidationFailed);
                if (!data.Tables.ContainsKey("users") || !data.Tables.ContainsKey("groups")) return (null, ErrorKeys.ValidationFailed);

                // 1. Файлы вложений: распаковываем в хранилище (перезапись), только безопасные пути "xx/64hex".
                Directory.CreateDirectory(_filesRoot);
                var restoredFiles = 0;
                foreach (var entry in zip.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!entry.FullName.StartsWith("files/", StringComparison.Ordinal)) continue;

                    var storedPath = entry.FullName["files/".Length..];
                    var fullPath = ResolveStoredPath(storedPath);
                    if (fullPath is null) continue;

                    Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                    entry.ExtractToFile(fullPath, overwrite: true);
                    restoredFiles++;
                }

                // 2. Замена данных в одной транзакции: удаление в обратном порядке (дети → родители), затем вставка.
                await using var conn = await _db.OpenAsync(ct).ConfigureAwait(false);
                await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

                for (var i = Tables.Length - 1; i >= 0; i--)
                    await conn.ExecuteAsync(new CommandDefinition($"DELETE FROM \"{Tables[i]}\"", transaction: tx, cancellationToken: ct)).ConfigureAwait(false);

                var counts = new Dictionary<string, int>();
                foreach (var table in Tables)
                {
                    if (!data.Tables.TryGetValue(table, out var rows) || rows is null)
                    {
                        counts[table] = 0;
                        continue;
                    }

                    // Колонки — из фактической схемы БД (защита от подстановки произвольных имён из архива).
                    var columns = (await conn.QueryAsync<string>(new CommandDefinition(
                        $"SELECT name FROM pragma_table_info('{table}')", transaction: tx, cancellationToken: ct)).ConfigureAwait(false))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

                    var inserted = 0;
                    foreach (var row in rows)
                    {
                        var keys = row.Keys.Where(columns.Contains).ToList();
                        if (keys.Count == 0) continue;

                        var parameters = new DynamicParameters();
                        var names = new List<string>(keys.Count);
                        for (var i = 0; i < keys.Count; i++)
                        {
                            names.Add("@p" + i);
                            parameters.Add("p" + i, NormalizeValue(row[keys[i]]));
                        }

                        var columnList = string.Join(", ", keys.Select(k => $"\"{k}\""));
                        var sql = $"INSERT INTO \"{table}\" ({columnList}) VALUES ({string.Join(", ", names)})";
                        await conn.ExecuteAsync(new CommandDefinition(sql, parameters, transaction: tx, cancellationToken: ct)).ConfigureAwait(false);
                        inserted++;
                    }
                    counts[table] = inserted;
                }

                await tx.CommitAsync(ct).ConfigureAwait(false);

                // 3. Живых соединений с импортированными сессиями нет: помечаем сессии неактивными и сбрасываем presence.
                await _sessions.DeactivateAllOnStartupAsync(ct).ConfigureAwait(false);

                _logger.LogInformation("Импорт данных завершён: пользователей {Users}, групп {Groups}, сообщений {Messages}, файлов {Files}",
                    counts.GetValueOrDefault("users"), counts.GetValueOrDefault("groups"), counts.GetValueOrDefault("messages"), restoredFiles);

                return (new ImportResultDto
                {
                    ImportedAt = TimeUtil.NowIso(),
                    ExportedAt = manifest.ExportedAt,
                    Tables = counts,
                    Files = restoredFiles
                }, null);
            }
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); }
            catch { /* временный файл мог остаться занятым — не критично */ }
        }
    }

    private static string ReadEntryText(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Значение из JSON (JsonElement) → тип, понятный SQLite-параметру.</summary>
    private static object? NormalizeValue(object? value) => value switch
    {
        null => null,
        JsonElement el => el.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.TryGetInt64(out var l) ? l : el.GetDouble(),
            JsonValueKind.True => 1L,
            JsonValueKind.False => 0L,
            _ => el.GetRawText()
        },
        _ => value
    };

    /// <summary>
    /// Безопасный путь файла вложения: stored_path вида "{2 hex}/{64 hex}".
    /// Возвращает полный путь внутри хранилища или null при попытке выхода за его пределы.
    /// </summary>
    private string? ResolveStoredPath(string storedPath)
    {
        if (string.IsNullOrEmpty(storedPath)) return null;
        var parts = storedPath.Split('/');
        if (parts.Length != 2) return null;
        if (parts[0].Length != 2 || !parts[0].All(Uri.IsHexDigit)) return null;
        if (parts[1].Length != 64 || !parts[1].All(Uri.IsHexDigit)) return null;

        var full = Path.GetFullPath(Path.Combine(_filesRoot, parts[0], parts[1]));
        var prefix = _filesRoot.EndsWith(Path.DirectorySeparatorChar) ? _filesRoot : _filesRoot + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
