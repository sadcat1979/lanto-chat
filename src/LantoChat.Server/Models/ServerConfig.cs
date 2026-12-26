namespace LantoChat.Server.Models;

/// <summary>Корневая модель config.yaml сервера LantoChat.</summary>
public sealed class ServerConfig
{
    public ServerSection Server { get; set; } = new();
    public DatabaseSection Database { get; set; } = new();
    public FilesSection Files { get; set; } = new();
    public LoggingSection Logging { get; set; } = new();
    public AuthSection Auth { get; set; } = new();
    public PresenceSection Presence { get; set; } = new();
    public SessionsSection Sessions { get; set; } = new();
    public UpdatesSection Updates { get; set; } = new();
    public CleanupSection Cleanup { get; set; } = new();
    public ClientCleanupSection ClientCleanup { get; set; } = new();
}

/// <summary>Сетевые параметры HTTP/WebSocket сервера.</summary>
public sealed class ServerSection
{
    public string Host { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 7800;
}

/// <summary>Параметры базы данных SQLite.</summary>
public sealed class DatabaseSection
{
    /// <summary>Путь к файлу БД относительно каталога сервера.</summary>
    public string Path { get; set; } = "data/lantochat.db";
}

/// <summary>Хранилище файлов вложений.</summary>
public sealed class FilesSection
{
    public string StoragePath { get; set; } = "data/files";
    public int MaxUploadSizeMb { get; set; } = 4096;
}

/// <summary>Логирование с ротацией.</summary>
public sealed class LoggingSection
{
    public string Path { get; set; } = "logs/server-.log";
    public int RetainedFileCount { get; set; } = 14;
    public int FileSizeLimitMb { get; set; } = 20;
    public string MinimumLevel { get; set; } = "Information";
}

/// <summary>Аутентификация: срок жизни токена и стоимость bcrypt.</summary>
public sealed class AuthSection
{
    public int TokenTtlDays { get; set; } = 30;
    public int BcryptWorkFactor { get; set; } = 11;
}

/// <summary>Presence: heartbeat и переход в away.</summary>
public sealed class PresenceSection
{
    public int HeartbeatIntervalSeconds { get; set; } = 15;
    public int AwayAfterSeconds { get; set; } = 60;
}

/// <summary>Сессии и мультилогин.</summary>
public sealed class SessionsSection
{
    /// <summary>Максимум одновременных сессий пользователя. 0 — без ограничения.</summary>
    public int MaxSessionsPerUser { get; set; } = 0;
}

/// <summary>Раздача обновлений клиента.</summary>
public sealed class UpdatesSection
{
    public string Path { get; set; } = "data/updates";
    public int ProtocolVersion { get; set; } = 1;
}

/// <summary>Серверная автоочистка (сообщения и файлы).</summary>
public sealed class CleanupSection
{
    public bool Enabled { get; set; } = true;
    /// <summary>Время ежедневного запуска "HH:mm" (локальное время сервера).</summary>
    public string Schedule { get; set; } = "22:00";
    /// <summary>Срок хранения сообщений и файлов, дней.</summary>
    public int RetentionDays { get; set; } = 90;
    /// <summary>Удалять ли файлы, на которые не осталось ссылок.</summary>
    public bool CleanupOrphanFiles { get; set; } = true;
}

/// <summary>Server-driven очистка клиентских данных.</summary>
public sealed class ClientCleanupSection
{
    public bool Enabled { get; set; } = true;
    public int RetentionDays { get; set; } = 30;
    /// <summary>Досылать пропущенную очистку при подключении клиента.</summary>
    public bool RunWhenClientConnects { get; set; } = true;
    /// <summary>Время ежедневного запуска "HH:mm" (локальное время сервера).</summary>
    public string Schedule { get; set; } = "03:00";
    public ClientCleanupCategoriesSection Categories { get; set; } = new();
}

/// <summary>Категории клиентской очистки (флаги).</summary>
public sealed class ClientCleanupCategoriesSection
{
    public bool MessageCache { get; set; } = true;
    public bool EmojiHistory { get; set; } = true;
    public bool DownloadedFiles { get; set; } = true;
    public bool AttachmentCache { get; set; } = true;
    public bool TempFiles { get; set; } = true;
    public bool PartialUpdates { get; set; } = true;
    public bool ClientLogs { get; set; } = true;

    /// <summary>Преобразовать флаги в список имён категорий.</summary>
    public List<string> ToList()
    {
        var list = new List<string>();
        if (MessageCache) list.Add(Shared.CleanupCategories.MessageCache);
        if (EmojiHistory) list.Add(Shared.CleanupCategories.EmojiHistory);
        if (DownloadedFiles) list.Add(Shared.CleanupCategories.DownloadedFiles);
        if (AttachmentCache) list.Add(Shared.CleanupCategories.AttachmentCache);
        if (TempFiles) list.Add(Shared.CleanupCategories.TempFiles);
        if (PartialUpdates) list.Add(Shared.CleanupCategories.PartialUpdates);
        if (ClientLogs) list.Add(Shared.CleanupCategories.ClientLogs);
        return list;
    }

    /// <summary>Установить флаги из списка имён категорий.</summary>
    public void SetFromList(IEnumerable<string> categories)
    {
        var set = new HashSet<string>(categories, StringComparer.OrdinalIgnoreCase);
        MessageCache = set.Contains(Shared.CleanupCategories.MessageCache);
        EmojiHistory = set.Contains(Shared.CleanupCategories.EmojiHistory);
        DownloadedFiles = set.Contains(Shared.CleanupCategories.DownloadedFiles);
        AttachmentCache = set.Contains(Shared.CleanupCategories.AttachmentCache);
        TempFiles = set.Contains(Shared.CleanupCategories.TempFiles);
        PartialUpdates = set.Contains(Shared.CleanupCategories.PartialUpdates);
        ClientLogs = set.Contains(Shared.CleanupCategories.ClientLogs);
    }
}
