using System.Diagnostics;
using System.IO;
using LantoChat.Shared;

namespace LantoChat.Client.Services;

/// <summary>
/// Установка обновления клиента: скачивание в updates\&lt;file&gt;.part с Range-докачкой
/// (до 3 попыток при несовпадении SHA-256), переименование в итоговый .exe и запуск
/// LantoChat.Updater.exe, который заменяет текущий файл после завершения клиента
/// (с бэкапом .bak и откатом при сбое) и перезапускает приложение.
/// </summary>
public sealed class UpdateInstaller
{
    /// <summary>Число попыток скачивания при несовпадении контрольной суммы.</summary>
    private const int MaxAttempts = 3;

    /// <summary>Файл состояния «скачано и готово к установке при выходе» (updates\pending_update.json).</summary>
    private static string PendingFile => Path.Combine(ClientPaths.Updates, "pending_update.json");

    /// <summary>Скачать обновление. Возвращает путь к итоговому файлу в updates\.</summary>
    /// <exception cref="ApiException">Ошибка сети или превышено число попыток (FileIntegrityFailed).</exception>
    public async Task<string> DownloadAsync(ApiClient api, UpdateCheckResponse check,
        IProgress<(long Received, long Total)>? progress = null, CancellationToken ct = default)
    {
        if (check is null || string.IsNullOrWhiteSpace(check.Filename) || string.IsNullOrWhiteSpace(check.Sha256))
            throw new ApiException(ErrorKeys.UpdateNotFound, 0);

        var dir = ClientPaths.Ensure(LocalCachePaths.UpdatesDir);
        var target = Path.Combine(dir, Path.GetFileName(check.Filename));
        var partPath = target + ".part";

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                await api.DownloadClientUpdateAsync(partPath, check.Size, check.Sha256,
                    progress is null ? null : (received, total) => progress.Report((received, total)), ct)
                    .ConfigureAwait(false);

                // SHA-256 сошёлся — переводим .part в итоговое имя.
                File.Move(partPath, target, overwrite: true);
                SavePending(target, check.Sha256, check.Version);
                return target;
            }
            catch (ApiException ex) when (ex.ErrorKey == ErrorKeys.FileIntegrityFailed && attempt < MaxAttempts)
            {
                // Контрольная сумма не сошлась: .part уже удалён, качаем заново.
            }
        }

        throw new ApiException(ErrorKeys.FileIntegrityFailed, 0);
    }

    /// <summary>
    /// Запустить LantoChat.Updater.exe: апдейтер дождётся завершения текущего процесса клиента,
    /// сверит SHA-256, заменит файл (с бэкапом .bak и откатом при сбое) и перезапустит клиент.
    /// </summary>
    /// <exception cref="FileNotFoundException">Апдейтер или текущий exe не найдены.</exception>
    /// <exception cref="InvalidOperationException">Не удалось запустить процесс апдейтера.</exception>
    public Process StartUpdater(string newFilePath, string? sha256)
    {
        var updater = LocalCachePaths.UpdaterExe;
        if (!File.Exists(updater))
            throw new FileNotFoundException("LantoChat.Updater.exe not found", updater);

        var target = Environment.ProcessPath;
        if (string.IsNullOrEmpty(target))
            throw new FileNotFoundException("Current executable path is unknown");

        var backup = target + ".bak";
        var args = $"--wait-pid={Environment.ProcessId} " +
                   $"--source=\"{newFilePath}\" " +
                   $"--target=\"{target}\" " +
                   $"--backup=\"{backup}\"" +
                   (string.IsNullOrWhiteSpace(sha256) ? "" : $" --sha256={sha256}") +
                   " --restart";

        var psi = new ProcessStartInfo(updater, args) { UseShellExecute = false };
        var process = Process.Start(psi);
        if (process is null)
            throw new InvalidOperationException($"Failed to start {updater}");
        return process;
    }

    // ---------- Установка при выходе (auto_install_updates_on_exit) ----------

    /// <summary>Сохранить состояние «скачано»: путь, SHA-256 и версия обновления.</summary>
    private static void SavePending(string path, string sha256, string? version)
    {
        try
        {
            ClientPaths.Ensure(ClientPaths.Updates);
            var json = System.Text.Json.JsonSerializer.Serialize(new PendingUpdate { Path = path, Sha256 = sha256, Version = version });
            File.WriteAllText(PendingFile + ".tmp", json);
            File.Move(PendingFile + ".tmp", PendingFile, overwrite: true);
        }
        catch
        {
            // Без состояния установка при выходе просто не сработает — не критично.
        }
    }

    /// <summary>Прочитать состояние «скачано» (null — обновление не скачивалось или уже установлено).</summary>
    public static PendingUpdate? TryGetPending()
    {
        try
        {
            if (!File.Exists(PendingFile)) return null;
            var pending = System.Text.Json.JsonSerializer.Deserialize<PendingUpdate>(File.ReadAllText(PendingFile));
            if (pending is null || string.IsNullOrWhiteSpace(pending.Path) || !File.Exists(pending.Path)) return null;
            return pending;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Удалить состояние «скачано» (после успешного запуска апдейтера).</summary>
    public static void ClearPending()
    {
        try { if (File.Exists(PendingFile)) File.Delete(PendingFile); } catch { /* не критично */ }
    }

    /// <summary>
    /// Удалить состояние, если обновление уже установлено (текущая версия >= скачанной):
    /// защита от повторной установки того же файла при следующих выходах.
    /// </summary>
    public static void ClearPendingIfInstalled()
    {
        var pending = TryGetPending();
        if (pending is null) return;
        if (string.IsNullOrWhiteSpace(pending.Version)) return;

        var current = MachineInfoProvider.ClientVersion;
        if (Version.TryParse(current, out var cur) && Version.TryParse(pending.Version, out var downloaded) && cur >= downloaded)
            ClearPending();
    }

    /// <summary>Состояние скачанного обновления для установки при выходе.</summary>
    public sealed class PendingUpdate
    {
        /// <summary>Путь к скачанному файлу обновления.</summary>
        public string Path { get; set; } = "";

        /// <summary>Ожидаемый SHA-256 файла.</summary>
        public string Sha256 { get; set; } = "";

        /// <summary>Версия обновления (для проверки «уже установлено»).</summary>
        public string? Version { get; set; }
    }
}
