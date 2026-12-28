namespace LantoChat.Shared;

/// <summary>Общие константы протокола LantoChat (общие для сервера, клиента и апдейтера).</summary>
public static class Protocol
{
    /// <summary>Версия протокола обмена. Сервер отклоняет несовместимых клиентов кодом 426.</summary>
    public const int Version = 1;

    /// <summary>Порт по умолчанию для HTTP/WebSocket API сервера.</summary>
    public const int DefaultPort = 7800;

    /// <summary>Интервал отправки heartbeat клиентом, секунды.</summary>
    public const int HeartbeatIntervalSeconds = 15;

    /// <summary>Время без активности, после которого пользователь считается "away", секунды.</summary>
    public const int AwayAfterSeconds = 60;

    /// <summary>Базовый размер чанка при передаче файлов, байт.</summary>
    public const int FileChunkSize = 512 * 1024;

    /// <summary>Максимальный размер отчёта клиентской очистки (поле errors), байт.</summary>
    public const int CleanupReportErrorsMaxBytes = 4 * 1024;

    /// <summary>Путь WebSocket-эндпоинта чата.</summary>
    public const string WebSocketPath = "/ws";
}

/// <summary>Имена типов WebSocket-сообщений (поле "type").</summary>
public static class WsMessageTypes
{
    // Клиент -> сервер
    public const string Hello = "hello";
    public const string Heartbeat = "heartbeat";
    public const string SendMessage = "message_send";
    public const string Ack = "ack";
    public const string ReactionToggle = "reaction_toggle";
    public const string CleanupReport = "cleanup_report";
    public const string Ping = "ping";

    // Сервер -> клиент
    public const string Welcome = "welcome";
    public const string Pong = "pong";
    public const string MessageNew = "message_new";
    public const string MessageDeleted = "message_deleted";
    public const string MessageEdited = "message_edited";
    public const string MessageStatusChanged = "message_status_changed";
    public const string ReactionChanged = "reaction_changed";
    public const string PresenceChanged = "presence_changed";
    public const string MessageReadSync = "message_read_sync";
    public const string UnreadChanged = "unread_changed";
    public const string GroupMembershipChanged = "group_membership_changed";
    public const string SessionConnected = "session_connected";
    public const string SessionDisconnected = "session_disconnected";
    public const string SessionTerminated = "session_terminated";
    public const string UserUpdated = "user_updated";
    public const string UserDeleted = "user_deleted";
    public const string CleanupCommand = "cleanup_command";
    public const string CleanupConfigUpdate = "cleanup_config_update";
    public const string ClientUpdateAvailable = "client_update_available";
    public const string Error = "error";
}

/// <summary>Ключи системных событий групп (поле systemEvent сообщения kind = "system").</summary>
public static class SystemEvents
{
    public const string GroupCreated = "group_created";
    public const string UserJoined = "user_joined";
    public const string UserLeft = "user_left";
    public const string MemberAdded = "member_added";
    public const string MemberRemoved = "member_removed";
    public const string UserConnected = "user_connected";
    public const string UserDisconnected = "user_disconnected";
}

/// <summary>Ключи ошибок API. Сервер возвращает ключ, клиент локализует его у себя.</summary>
public static class ErrorKeys
{
    public const string Unauthorized = "auth.unauthorized";
    public const string Forbidden = "auth.forbidden";
    public const string InvalidCredentials = "auth.invalid_credentials";
    public const string InvalidPassword = "auth.invalid_password";
    public const string PasswordSame = "auth.password_same";
    public const string PasswordDefaultForbidden = "auth.password_default_forbidden";
    public const string RegistrationDisabled = "auth.registration_disabled";
    public const string UserNotFound = "user.not_found";
    public const string UsernameTaken = "user.username_taken";
    public const string UsernameInvalid = "user.username_invalid";
    public const string PasswordTooShort = "user.password_too_short";
    public const string CannotDeleteFirstAdmin = "user.cannot_delete_first_admin";
    public const string GroupNotFound = "group.not_found";
    public const string GroupCannotLeaveSystem = "group.cannot_leave_system";
    public const string GroupCannotDeleteSystem = "group.cannot_delete_system";
    public const string GroupCannotRenameSystem = "group.cannot_rename_system";
    public const string GroupNameRequired = "group.name_required";
    public const string NotGroupMember = "group.not_member";
    public const string MessageNotFound = "message.not_found";
    public const string AttachmentNotFound = "attachment.not_found";
    public const string FileIntegrityFailed = "file.integrity_failed";
    public const string FileTooLarge = "file.too_large";
    public const string UploadNotFound = "upload.not_found";
    public const string UploadIncomplete = "upload.incomplete";
    public const string SessionNotFound = "session.not_found";
    public const string SessionTerminated = "session.terminated";
    public const string SessionLimitReached = "session.limit_reached";
    public const string NoActiveSessions = "session.none_active";
    public const string UpdateNotFound = "update.not_found";
    public const string UpdateVersionInvalid = "update.version_invalid";
    public const string ValidationFailed = "validation.failed";
    public const string ClientVersionUnsupported = "client.version_unsupported";
    public const string InternalError = "server.internal_error";
}

/// <summary>Имена категорий клиентской очистки (используются в конфиге и командах).</summary>
public static class CleanupCategories
{
    public const string MessageCache = "message_cache";
    public const string EmojiHistory = "emoji_history";
    public const string DownloadedFiles = "downloaded_files";
    public const string AttachmentCache = "attachment_cache";
    public const string TempFiles = "temp_files";
    public const string PartialUpdates = "partial_updates";
    public const string ClientLogs = "client_logs";

    /// <summary>Все известные категории в порядке отображения.</summary>
    public static readonly string[] All =
    {
        MessageCache, EmojiHistory, DownloadedFiles, AttachmentCache, TempFiles, PartialUpdates, ClientLogs
    };
}
