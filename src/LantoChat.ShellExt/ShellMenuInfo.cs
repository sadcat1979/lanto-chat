using System.Globalization;
using System.Resources;
using Microsoft.Win32;

namespace LantoChat.ShellExt;

/// <summary>
/// Сведения пункта контекстного меню: подпись, иконка и путь к клиенту.
/// Источник истины — классический ключ реестра LantoChatSend, который
/// регистрирует и локализует сам клиент при запуске (ShellContextMenu.Register).
/// Значения читаются один раз и кешируются: методы IExplorerCommand вызываются
/// на потоке рендеринга меню и не должны обращаться к диску/реестру каждый раз.
/// </summary>
public static class ShellMenuInfo
{
    /// <summary>Ключ реестра классического пункта меню (HKCU, без прав администратора).</summary>
    private const string MenuKey = @"Software\Classes\*\shell\LantoChatSend";

    /// <summary>Ресурсы подписи (fallback, если пункт ещё не регистрировался клиентом).</summary>
    private static readonly ResourceManager Resources =
        new("LantoChat.ShellExt.ShellStrings", typeof(ShellMenuInfo).Assembly);

    private static bool _loaded;
    private static string _title = "";
    private static string? _icon;
    private static string? _clientExe;

    /// <summary>Подпись пункта меню на текущем языке.</summary>
    public static string Title
    {
        get
        {
            Load();
            return _title;
        }
    }

    /// <summary>Строка иконки пункта (путь к exe клиента) или null.</summary>
    public static string? Icon
    {
        get
        {
            Load();
            return _icon;
        }
    }

    /// <summary>Путь к LantoChat.Client.exe или null, если пункт не зарегистрирован.</summary>
    public static string? ClientExe
    {
        get
        {
            Load();
            return _clientExe;
        }
    }

    private static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(MenuKey);
            if (key is not null)
            {
                if (key.GetValue("MUIVerb") is string verb && !string.IsNullOrWhiteSpace(verb))
                    _title = verb;
                if (key.GetValue("Icon") is string icon && !string.IsNullOrWhiteSpace(icon))
                    _icon = icon;

                using var cmdKey = Registry.CurrentUser.OpenSubKey(MenuKey + @"\command");
                if (cmdKey?.GetValue("") is string command && command.Length > 1 && command[0] == '"')
                {
                    // Формат команды: "C:\...\LantoChat.Client.exe" --send "%1".
                    var end = command.IndexOf('"', 1);
                    if (end > 1) _clientExe = command[1..end];
                }
            }
        }
        catch
        {
            // Реестр недоступен — подпись уйдёт в ресурсный fallback.
        }

        if (string.IsNullOrWhiteSpace(_title))
        {
            try
            {
                _title = Resources.GetString("SendToLantoChat", CultureInfo.CurrentUICulture)
                    ?? Resources.GetString("SendToLantoChat", CultureInfo.InvariantCulture)
                    ?? "Отправить в LantoChat";
            }
            catch
            {
                _title = "Отправить в LantoChat";
            }
        }
    }
}
