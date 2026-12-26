using System.IO;

namespace LantoChat.Client.Services;

/// <summary>
/// Пути клиентских данных для server-driven очистки (cleanup_command) и белый список
/// файлов/папок, которые очистка НИКОГДА не трогает: настройки, авторизация, черновики,
/// апдейтер и валидные установщики обновлений.
/// </summary>
public static class LocalCachePaths
{
    /// <summary>Кэш недавних эмодзи: cache\emojis\recent.json (категория emoji_history).</summary>
    public static string EmojiHistoryFile => Path.Combine(ClientPaths.EmojiCache, "recent.json");

    /// <summary>Каталог обновлений: updates\ (категория partial_updates — только *.part).</summary>
    public static string UpdatesDir => ClientPaths.Updates;

    /// <summary>Апдейтер updater\LantoChat.Updater.exe — не удалять никогда.</summary>
    public static string UpdaterExe => Path.Combine(ClientPaths.LocalData, "updater", "LantoChat.Updater.exe");

    /// <summary>Черновики сообщений: drafts\ — не удалять никогда.</summary>
    public static string DraftsDir => Path.Combine(ClientPaths.AppData, "drafts");

    /// <summary>Состояние клиентской очистки: отчёты, кэш конфига, журнал команд.</summary>
    public static string CleanupStateDir => Path.Combine(ClientPaths.LocalData, "cache", "cleanup");

    /// <summary>Неотправленные отчёты cleanup_report (досылка при подключении к серверу).</summary>
    public static string PendingReportsFile => Path.Combine(CleanupStateDir, "pending.json");

    /// <summary>Кэшированный cleanup_config_update — локальный fallback расписания.</summary>
    public static string ConfigCacheFile => Path.Combine(CleanupStateDir, "config.json");

    /// <summary>Журнал выполненных команд очистки (идемпотентность по command_id).</summary>
    public static string HistoryFile => Path.Combine(CleanupStateDir, "history.json");

    /// <summary>Файл входит в белый список защищённых — удалять нельзя.</summary>
    public static bool IsProtectedFile(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Equals("settings.json", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Equals("auth.json", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.Equals(UpdaterExe, StringComparison.OrdinalIgnoreCase)) return true;

        // Валидные установщики обновлений (*.exe без .part) не удалять.
        var dir = Path.GetDirectoryName(path) ?? "";
        if (dir.Equals(UpdatesDir, StringComparison.OrdinalIgnoreCase) &&
            name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    /// <summary>Каталог в белом списке — очистка не заходит внутрь.</summary>
    public static bool IsProtectedDir(string path) =>
        path.Equals(DraftsDir, StringComparison.OrdinalIgnoreCase) ||
        path.Equals(ClientPaths.AppData, StringComparison.OrdinalIgnoreCase);

    /// <summary>Путь — симлинк/джанкшен (ReparsePoint): не удалять и не следовать внутрь.</summary>
    public static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            // Недоступный путь считаем непроходимым.
            return false;
        }
    }
}
