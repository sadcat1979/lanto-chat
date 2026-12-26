using Microsoft.Win32;

namespace LantoChat.Client.Services;

/// <summary>
/// Пункт контекстного меню Explorer «Отправить в LantoChat» / «Send to LantoChat».
/// Регистрируется в HKCU (без прав администратора) для файлов (*) и папок (directory);
/// подпись (MUIVerb) перезаписывается при смене языка, command — при каждом запуске,
/// чтобы путь к exe оставался актуальным.
/// </summary>
public static class ShellContextMenu
{
    /// <summary>Ключи реестра: класс «все файлы» и класс «папки».</summary>
    private static readonly string[] KeyPaths =
    {
        @"Software\Classes\*\shell\LantoChatSend",
        @"Software\Classes\directory\shell\LantoChatSend",
    };

    /// <summary>Создать/обновить пункт меню: подпись, иконка и команда запуска с --send "%1".</summary>
    public static void Register(string exePath, string verb)
    {
        if (string.IsNullOrWhiteSpace(exePath) || string.IsNullOrWhiteSpace(verb)) return;

        foreach (var keyPath in KeyPaths)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(keyPath);
                if (key is null) continue;
                key.SetValue("MUIVerb", verb);
                key.SetValue("Icon", "\"" + exePath + "\"");
                using var command = key.CreateSubKey("command");
                command?.SetValue("", "\"" + exePath + "\" --send \"%1\"");
            }
            catch
            {
                // Нет доступа к реестру — пункт меню просто не обновится.
            }
        }
    }

    /// <summary>Удалить пункт контекстного меню (вызывается при удалении приложения).</summary>
    public static void Unregister()
    {
        foreach (var keyPath in KeyPaths)
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
            }
            catch
            {
                // Ключ уже удалён или недоступен — не критично.
            }
        }
    }
}
