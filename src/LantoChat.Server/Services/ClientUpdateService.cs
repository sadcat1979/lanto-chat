using System.Security.Cryptography;
using System.Text.RegularExpressions;
using LantoChat.Server.Models;
using LantoChat.Server.Storage;
using LantoChat.Shared;

namespace LantoChat.Server.Services;

/// <summary>
/// Раздача обновлений клиента: публикация файла (POST /api/admin/client/publish),
/// манифест data/updates/manifest.json, проверка версии (check) и скачивание с Range.
/// </summary>
public sealed partial class ClientUpdateService
{
    private const string ManifestFileName = "manifest.json";

    private readonly UpdatesSection _updates;
    private readonly ServerPaths _paths;
    private readonly ILogger<ClientUpdateService> _logger;

    private readonly string _updatesRoot;
    private readonly string _manifestPath;

    /// <summary>Кэш манифеста: (время изменения файла, манифест).</summary>
    private (DateTime ModifiedUtc, UpdateManifest Manifest)? _cache;

    public ClientUpdateService(UpdatesSection updates, ServerPaths paths, ILogger<ClientUpdateService> logger)
    {
        _updates = updates;
        _paths = paths;
        _logger = logger;
        _updatesRoot = Path.GetFullPath(Path.IsPathRooted(updates.Path)
            ? updates.Path
            : Path.Combine(paths.RootDir, updates.Path));
        _manifestPath = Path.Combine(_updatesRoot, ManifestFileName);
    }

    /// <summary>Каталог обновлений (для диагностики).</summary>
    public string UpdatesRoot => _updatesRoot;

    [GeneratedRegex(@"^\d+\.\d+\.\d+$")]
    private static partial Regex VersionRegex();

    // ---------- Манифест ----------

    /// <summary>Текущий опубликованный манифест или null, если обновления ещё не публиковались.</summary>
    public UpdateManifest? GetManifest()
    {
        if (!File.Exists(_manifestPath)) return null;

        var modified = File.GetLastWriteTimeUtc(_manifestPath);
        if (_cache is { } cached && cached.ModifiedUtc == modified) return cached.Manifest;

        try
        {
            var manifest = JsonDefaults.Deserialize<UpdateManifest>(File.ReadAllText(_manifestPath));
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Version) || string.IsNullOrWhiteSpace(manifest.Filename))
                return null;

            _cache = (modified, manifest);
            return manifest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _logger.LogWarning(ex, "Не удалось прочитать манифест обновлений {Path}", _manifestPath);
            return null;
        }
    }

    // ---------- Публикация ----------

    /// <summary>
    /// Опубликовать обновление: сохранить файл как LantoChat.Client-{version}.exe,
    /// посчитать SHA-256 и размер, атомарно записать manifest.json.
    /// </summary>
    public async Task<(UpdateManifest? Manifest, string? Error)> PublishAsync(
        Stream file,
        string? version,
        string? minVersion,
        string? changelogRu,
        string? changelogEn,
        CancellationToken ct = default)
    {
        version = version?.Trim();
        minVersion = minVersion?.Trim();

        if (string.IsNullOrEmpty(version) || !VersionRegex().IsMatch(version) || !Version.TryParse(version, out var v))
            return (null, ErrorKeys.UpdateVersionInvalid);
        if (string.IsNullOrEmpty(minVersion) || !VersionRegex().IsMatch(minVersion) || !Version.TryParse(minVersion, out var minV))
            return (null, ErrorKeys.UpdateVersionInvalid);
        // Минимальная поддерживаемая версия не может быть новее публикуемой.
        if (minV > v) return (null, ErrorKeys.UpdateVersionInvalid);

        Directory.CreateDirectory(_updatesRoot);
        var fileName = $"LantoChat.Client-{version}.exe";
        var targetPath = Path.Combine(_updatesRoot, fileName);
        var tempPath = Path.Combine(_updatesRoot, $"publish-{Guid.NewGuid():N}.tmp");

        long size;
        string sha256;
        try
        {
            // 1. Потоково сохраняем файл во временный и одновременно считаем SHA-256.
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                await using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                {
                    var buffer = new byte[64 * 1024];
                    size = 0;
                    int read;
                    while ((read = await file.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        size += read;
                    }
                    await output.FlushAsync(ct).ConfigureAwait(false);
                }
                sha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            }

            if (size == 0)
            {
                TryDelete(tempPath);
                return (null, ErrorKeys.ValidationFailed);
            }

            // 2. Атомарно перемещаем на итоговое имя (перезапись при повторной публикации той же версии).
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }

        var manifest = new UpdateManifest
        {
            Version = version,
            MinVersion = minVersion,
            Filename = fileName,
            Sha256 = sha256,
            Size = size,
            ReleasedAt = TimeUtil.NowIso(),
            ChangelogRu = string.IsNullOrWhiteSpace(changelogRu) ? null : changelogRu.Trim(),
            ChangelogEn = string.IsNullOrWhiteSpace(changelogEn) ? null : changelogEn.Trim(),
            ProtocolVersion = Protocol.Version
        };

        // 3. Атомарная запись манифеста (tmp + переименование), чтобы клиенты не увидели полузаписанный файл.
        var manifestTmp = _manifestPath + ".tmp";
        await File.WriteAllTextAsync(manifestTmp, JsonDefaults.Serialize(manifest), ct).ConfigureAwait(false);
        File.Move(manifestTmp, _manifestPath, overwrite: true);
        _cache = null;

        _logger.LogInformation("Опубликовано обновление клиента {Version} (min {MinVersion}), файл {FileName}, {Size} байт, SHA-256 {Sha256}",
            manifest.Version, manifest.MinVersion, manifest.Filename, manifest.Size, manifest.Sha256);
        return (manifest, null);
    }

    // ---------- Проверка версии ----------

    /// <summary>
    /// Проверить наличие обновления. currentVersion — версия клиента; locale — язык для changelog;
    /// protocolVersion — версия протокола клиента (если ниже требуемой — ответ 426).
    /// </summary>
    public (UpdateCheckResponse Response, bool UpgradeRequired) Check(string? currentVersion, string? locale, int? protocolVersion)
    {
        var manifest = GetManifest();
        var response = new UpdateCheckResponse { UpdateAvailable = false, ForceUpdate = false };

        if (manifest is null)
            return (response, false);

        // Несовместимый протокол клиента: обновление не решит проблему совместимости — отвечаем 426.
        if (protocolVersion.HasValue && protocolVersion.Value < manifest.ProtocolVersion)
            return (response, true);

        if (!TryParseVersion(currentVersion, out var current))
            current = new Version(0, 0, 0);

        var latest = TryParseVersion(manifest.Version, out var lv) ? lv : new Version(0, 0, 0);
        var min = TryParseVersion(manifest.MinVersion, out var mv) ? mv : new Version(0, 0, 0);

        // Файл обновления должен существовать — иначе предлагать нечего.
        if (!File.Exists(Path.Combine(_updatesRoot, manifest.Filename)))
            return (response, false);

        var english = !string.IsNullOrWhiteSpace(locale) && locale.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        response.UpdateAvailable = latest > current;
        response.ForceUpdate = min > current;
        response.Version = manifest.Version;
        response.MinVersion = manifest.MinVersion;
        response.Filename = manifest.Filename;
        response.Sha256 = manifest.Sha256;
        response.Size = manifest.Size;
        response.ReleasedAt = manifest.ReleasedAt;
        response.Changelog = english
            ? manifest.ChangelogEn ?? manifest.ChangelogRu
            : manifest.ChangelogRu ?? manifest.ChangelogEn;

        return (response, false);
    }

    // ---------- Скачивание ----------

    /// <summary>Файл текущего обновления для скачивания (null, если не опубликовано или файл отсутствует).</summary>
    public (string? FullPath, UpdateManifest? Manifest) GetDownloadFile()
    {
        var manifest = GetManifest();
        if (manifest is null) return (null, null);

        var fullPath = Path.Combine(_updatesRoot, Path.GetFileName(manifest.Filename));
        return File.Exists(fullPath) ? (fullPath, manifest) : (null, null);
    }

    /// <summary>Разбор версии "x.y.z" (допускается также "x.y").</summary>
    private static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(text)) return false;
        return Version.TryParse(text.Trim(), out var parsed) && (version = parsed) is not null;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* временный файл мог остаться занятым — не критично */ }
    }
}
