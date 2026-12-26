namespace LantoChat.Updater;

/// <summary>
/// LantoChat.Updater — вспомогательный процесс установки обновлений клиента.
/// Запускается клиентом с параметрами:
///   --wait-pid=&lt;PID&gt; --source=&lt;новый файл&gt; --target=&lt;текущий файл&gt; --restart --backup=&lt;резервная копия&gt;
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (!UpdaterOptions.TryParse(args, out var options, out var error))
        {
            Console.Error.WriteLine(error);
            return UpdaterService.ExitArgs;
        }

        try
        {
            return await UpdaterService.RunAsync(options).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return UpdaterService.ExitReplace;
        }
    }
}
