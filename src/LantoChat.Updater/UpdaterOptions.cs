namespace LantoChat.Updater;

/// <summary>
/// Параметры командной строки апдейтера:
///   --wait-pid=&lt;PID&gt;      дождаться завершения процесса клиента;
///   --source=&lt;путь&gt;       новый файл (скачанный клиентом);
///   --target=&lt;путь&gt;       текущий файл клиента, который заменяется;
///   --backup=&lt;путь&gt;       резервная копия текущего файла (для отката при сбое);
///   --sha256=&lt;hex&gt;        ожидаемый SHA-256 нового файла (необязательно);
///   --timeout=&lt;сек&gt;       сколько ждать завершения процесса (по умолчанию 60);
///   --restart             запустить обновлённый клиент после замены;
///   --updated             (передаётся клиенту при перезапуске) — клиент запущен после обновления.
/// </summary>
internal sealed class UpdaterOptions
{
    public int WaitPid { get; private set; }
    public string Source { get; private set; } = "";
    public string Target { get; private set; } = "";
    public string? Backup { get; private set; }
    public string? Sha256 { get; private set; }
    public int TimeoutSeconds { get; private set; } = 60;
    public bool Restart { get; private set; }

    /// <summary>Разобрать аргументы. При ошибке возвращает false и текст ошибки.</summary>
    public static bool TryParse(string[] args, out UpdaterOptions options, out string error)
    {
        options = new UpdaterOptions();
        error = "";

        foreach (var arg in args)
        {
            if (arg.Equals("--restart", StringComparison.OrdinalIgnoreCase))
            {
                options.Restart = true;
                continue;
            }
            if (arg.Equals("--updated", StringComparison.OrdinalIgnoreCase)) continue;

            var eq = arg.IndexOf('=');
            if (eq <= 0)
            {
                error = $"Неизвестный аргумент: {arg}";
                return false;
            }

            var name = arg[..eq].ToLowerInvariant();
            var value = arg[(eq + 1)..].Trim().Trim('"');

            switch (name)
            {
                case "--wait-pid":
                    if (!int.TryParse(value, out var pid) || pid < 0)
                    {
                        error = $"Некорректный --wait-pid: {value}";
                        return false;
                    }
                    options.WaitPid = pid;
                    break;

                case "--source":
                    options.Source = Path.GetFullPath(value);
                    break;

                case "--target":
                    options.Target = Path.GetFullPath(value);
                    break;

                case "--backup":
                    options.Backup = Path.GetFullPath(value);
                    break;

                case "--sha256":
                    options.Sha256 = value.ToLowerInvariant();
                    break;

                case "--timeout":
                    if (!int.TryParse(value, out var timeout) || timeout < 0 || timeout > 600)
                    {
                        error = $"Некорректный --timeout: {value}";
                        return false;
                    }
                    options.TimeoutSeconds = timeout;
                    break;

                default:
                    error = $"Неизвестный аргумент: {arg}";
                    return false;
            }
        }

        if (string.IsNullOrEmpty(options.Source))
        {
            error = "Не указан --source";
            return false;
        }
        if (string.IsNullOrEmpty(options.Target))
        {
            error = "Не указан --target";
            return false;
        }
        if (options.Source.Equals(options.Target, StringComparison.OrdinalIgnoreCase))
        {
            error = "--source и --target указывают на один файл";
            return false;
        }

        return true;
    }
}
