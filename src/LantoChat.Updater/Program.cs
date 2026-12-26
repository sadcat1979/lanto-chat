namespace LantoChat.Updater;

/// <summary>
/// LantoChat.Updater — вспомогательный процесс установки обновлений клиента.
/// Запускается клиентом с параметрами:
///   --wait-pid=&lt;PID&gt; --source=&lt;новый файл&gt; --target=&lt;текущий файл&gt; --restart --backup=&lt;резервная копия&gt;
/// Полная реализация — на этапе 14 плана.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        // Этап 1: каркас. Аргументы командной строки обрабатываются в UpdaterService (этап 14).
        Console.WriteLine("LantoChat.Updater");
        return args.Length == 0 ? 2 : 0;
    }
}
