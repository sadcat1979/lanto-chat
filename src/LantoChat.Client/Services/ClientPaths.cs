using System.IO;

namespace LantoChat.Client.Services;

/// <summary>
/// Пути клиентских данных LantoChat.
/// Настройки и авторизация — в %APPDATA%\LantoChat (settings.json, auth.json),
/// кэш, временные файлы, логи и обновления — в %LOCALAPPDATA%\LantoChat,
/// скачанные файлы — в Downloads\LantoChat.
/// </summary>
public static class ClientPaths
{
    /// <summary>%APPDATA%\LantoChat — настройки и авторизация (очистке не подлежат).</summary>
    public static string AppData { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LantoChat");

    /// <summary>%LOCALAPPDATA%\LantoChat — корень кэша и временных файлов.</summary>
    public static string LocalData { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LantoChat");

    /// <summary>Кэш сообщений: cache\messages\</summary>
    public static string MessageCache { get; } = Path.Combine(LocalData, "cache", "messages");

    /// <summary>Кэш вложений (превью): cache\attachments\</summary>
    public static string AttachmentCache { get; } = Path.Combine(LocalData, "cache", "attachments");

    /// <summary>История недавних эмодзи: cache\emojis\recent.json</summary>
    public static string EmojiCache { get; } = Path.Combine(LocalData, "cache", "emojis");

    /// <summary>Временные файлы (в т.ч. zip-архивы папок перед отправкой): temp\</summary>
    public static string Temp { get; } = Path.Combine(LocalData, "temp");

    /// <summary>Логи клиента: logs\</summary>
    public static string Logs { get; } = Path.Combine(LocalData, "logs");

    /// <summary>Скачанные обновления и .part-файлы: updates\</summary>
    public static string Updates { get; } = Path.Combine(LocalData, "updates");

    /// <summary>Папка для скачанных вложений: %USERPROFILE%\Downloads\LantoChat.</summary>
    public static string Downloads { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "LantoChat");

    /// <summary>Убедиться, что папка существует, и вернуть её путь.</summary>
    public static string Ensure(string folder)
    {
        Directory.CreateDirectory(folder);
        return folder;
    }
}
