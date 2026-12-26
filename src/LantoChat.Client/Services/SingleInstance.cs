using System.IO;
using System.IO.Pipes;
using System.Text;

namespace LantoChat.Client.Services;

/// <summary>
/// Single-instance клиента: именованный мьютекс Global\LantoChat.Client.&lt;InstallId&gt;
/// и именованный pipe для передачи команды (путь файла из контекстного меню Explorer)
/// уже работающему экземпляру. Второй экземпляр завершается после отправки команды.
/// </summary>
public static class SingleInstance
{
    /// <summary>Файл со стабильным идентификатором установки (создаётся при первом запуске).</summary>
    private static string InstallIdFile => Path.Combine(ClientPaths.LocalData, "install_id");

    /// <summary>Имя pipe для передачи команд работающему экземпляру.</summary>
    private static string PipeName(string instanceId) => "LantoChat.Client." + instanceId;

    /// <summary>
    /// Захватить мьютекс экземпляра. true — это основной экземпляр;
    /// false — уже работает другой экземпляр (мьютекс нужно освободить вызывающим кодом).
    /// </summary>
    public static Mutex AcquireMutex(string instanceId, out bool isFirst)
    {
        var mutex = new Mutex(true, @"Global\LantoChat.Client." + instanceId, out isFirst);
        return mutex;
    }

    /// <summary>Прочитать или создать InstallId (GUID, один раз на установку).</summary>
    public static string LoadOrCreateInstallId()
    {
        try
        {
            if (File.Exists(InstallIdFile))
            {
                var existing = File.ReadAllText(InstallIdFile).Trim();
                if (existing.Length > 0) return existing;
            }
        }
        catch
        {
            // Недоступный файл — сгенерируем новый идентификатор ниже.
        }

        var id = Guid.NewGuid().ToString("N");
        try
        {
            ClientPaths.Ensure(ClientPaths.LocalData);
            File.WriteAllText(InstallIdFile, id, Encoding.UTF8);
        }
        catch
        {
            // Если записать не удалось — идентификатор работает только на время процесса.
        }
        return id;
    }

    /// <summary>
    /// Отправить команду работающему экземпляру: paths — файлы/папки из контекстного меню
    /// (пустой список — просто показать окно). false — экземпляр не отвечает.
    /// </summary>
    public static bool TryNotify(string instanceId, IReadOnlyList<string> paths)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName(instanceId), PipeDirection.Out,
                PipeOptions.Asynchronous);
            client.Connect(1500);
            using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
            foreach (var path in paths) writer.WriteLine(path);
            return true;
        }
        catch
        {
            // Нет слушателя или pipe недоступен — сообщить не удалось.
            return false;
        }
    }

    /// <summary>
    /// Слушать pipe в фоне: на каждую команду (список путей или пустой список) вызывать handler.
    /// Цикл не завершается — перезапуск слушателя после каждой команды.
    /// </summary>
    public static void Listen(string instanceId, Action<string[]> handler)
    {
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName(instanceId), PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync().ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var text = await reader.ReadToEndAsync().ConfigureAwait(false);
                    var paths = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    handler(paths);
                }
                catch
                {
                    // Ошибка pipe не должна убивать приложение — пробуем снова.
                    await Task.Delay(500).ConfigureAwait(false);
                }
            }
        });
    }
}
