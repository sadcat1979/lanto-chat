using System.Diagnostics;
using System.Security.Cryptography;

namespace LantoChat.Updater;

/// <summary>
/// Установка обновления клиента:
/// 1. дождаться завершения процесса клиента (--wait-pid);
/// 2. проверить новый файл (существование, SHA-256, если указан);
/// 3. сохранить резервную копию текущего файла (--backup);
/// 4. заменить текущий файл новым (с повторами, если файл ещё занят);
/// 5. при сбое — откатиться из резервной копии;
/// 6. при --restart — запустить обновлённый клиент с флагом --updated.
/// Коды возврата: 0 — успех, 1 — аргументы, 2 — ожидание процесса, 3 — замена/откат, 4 — перезапуск.
/// </summary>
internal static class UpdaterService
{
    public const int ExitOk = 0;
    public const int ExitArgs = 1;
    public const int ExitWait = 2;
    public const int ExitReplace = 3;
    public const int ExitRestart = 4;

    /// <summary>Количество попыток заменить файл, если он ещё занят (антивирус, задержка освобождения).</summary>
    private const int ReplaceAttempts = 20;
    private static readonly TimeSpan ReplaceRetryDelay = TimeSpan.FromMilliseconds(250);

    private static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "logs", "updater.log");

    public static async Task<int> RunAsync(UpdaterOptions options, CancellationToken ct = default)
    {
        Log($"Старт: source={options.Source}, target={options.Target}, backup={options.Backup}, waitPid={options.WaitPid}, restart={options.Restart}");

        // 1. Ждём завершения процесса клиента, иначе файл занят и заменить его не получится.
        if (options.WaitPid > 0)
        {
            var waitCode = await WaitForProcessExitAsync(options.WaitPid, TimeSpan.FromSeconds(options.TimeoutSeconds), ct).ConfigureAwait(false);
            if (waitCode != ExitOk)
            {
                Log($"Процесс {options.WaitPid} не завершился за {options.TimeoutSeconds} с — обновление отменено");
                return waitCode;
            }
        }

        // 2. Проверяем новый файл до любых изменений.
        if (!File.Exists(options.Source))
        {
            Log($"Новый файл не найден: {options.Source}");
            return ExitReplace;
        }
        if (!string.IsNullOrEmpty(options.Sha256))
        {
            var actual = await ComputeSha256Async(options.Source, ct).ConfigureAwait(false);
            if (!string.Equals(actual, options.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                Log($"SHA-256 нового файла не совпал: ожидался {options.Sha256}, получен {actual}");
                return ExitReplace;
            }
        }

        // 3. Резервная копия текущего файла (если он есть).
        var targetExisted = File.Exists(options.Target);
        var backupPath = options.Backup;
        if (targetExisted && !string.IsNullOrEmpty(backupPath))
        {
            try
            {
                var backupDir = Path.GetDirectoryName(backupPath);
                if (!string.IsNullOrEmpty(backupDir)) Directory.CreateDirectory(backupDir);
                File.Copy(options.Target, backupPath, overwrite: true);
                Log($"Резервная копия создана: {backupPath}");
            }
            catch (Exception ex)
            {
                Log($"Не удалось создать резервную копию: {ex.Message}");
                return ExitReplace;
            }
        }

        // 4. Замена файла с повторами: после выхода клиента ОС может освобождать файл не мгновенно.
        var replaced = false;
        Exception? lastError = null;
        for (var attempt = 1; attempt <= ReplaceAttempts && !replaced; attempt++)
        {
            try
            {
                var targetDir = Path.GetDirectoryName(options.Target);
                if (!string.IsNullOrEmpty(targetDir)) Directory.CreateDirectory(targetDir);
                File.Copy(options.Source, options.Target, overwrite: true);
                replaced = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError = ex;
                if (attempt < ReplaceAttempts) await Task.Delay(ReplaceRetryDelay, ct).ConfigureAwait(false);
            }
        }

        if (!replaced)
        {
            // 5. Откат: восстанавливаем прежний файл из резервной копии или удаляем недописанный новый.
            Log($"Не удалось заменить файл: {lastError?.Message}. Выполняется откат");
            Rollback(options.Target, backupPath, targetExisted);
            return ExitReplace;
        }
        Log($"Файл заменён: {options.Target}");

        // 6. Перезапуск обновлённого клиента.
        if (options.Restart)
        {
            try
            {
                var startInfo = new ProcessStartInfo(options.Target)
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(options.Target) ?? ""
                };
                startInfo.ArgumentList.Add("--updated");
                Process.Start(startInfo);
                Log("Обновлённый клиент запущен");
            }
            catch (Exception ex)
            {
                Log($"Не удалось запустить обновлённый клиент: {ex.Message}. Выполняется откат");
                Rollback(options.Target, backupPath, targetExisted);
                return ExitRestart;
            }
        }

        Log("Обновление завершено успешно");
        return ExitOk;
    }

    /// <summary>Ждать завершения процесса. Если процесса уже нет — успех.</summary>
    private static async Task<int> WaitForProcessExitAsync(int pid, TimeSpan timeout, CancellationToken ct)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            return ExitOk; // процесс уже завершён
        }

        using (process)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeout);
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                return ExitOk;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return ExitWait; // не дождались за отведённое время
            }
        }
    }

    /// <summary>Восстановить прежний файл из резервной копии; если его не было — удалить недописанный.</summary>
    private static void Rollback(string target, string? backupPath, bool targetExisted)
    {
        try
        {
            if (!string.IsNullOrEmpty(backupPath) && File.Exists(backupPath))
            {
                File.Copy(backupPath, target, overwrite: true);
                Log($"Откат выполнен из {backupPath}");
            }
            else if (!targetExisted)
            {
                if (File.Exists(target)) File.Delete(target);
                Log("Откат: удалён недописанный файл");
            }
        }
        catch (Exception ex)
        {
            Log($"Откат не удался: {ex.Message}");
        }
    }

    /// <summary>SHA-256 файла (hex, нижний регистр).</summary>
    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Запись в logs/updater.log рядом с апдейтером (простая ротация по размеру).</summary>
    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 1024 * 1024)
            {
                var old = LogPath + ".old";
                if (File.Exists(old)) File.Delete(old);
                File.Move(LogPath, old);
            }
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // Логирование не должно ломать обновление.
        }
    }
}
