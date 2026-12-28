namespace LantoChat.Shared;

/// <summary>Пользователь системы (без чувствительных данных).</summary>
public sealed class UserDto
{
    public long Id { get; set; }
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Role { get; set; } = "user";
    /// <summary>Пароль пользователя совпадает с паролем администратора по умолчанию.</summary>
    public bool IsDefaultPassword { get; set; }
    /// <summary>Необязательный мобильный телефон.</summary>
    public string? MobilePhone { get; set; }
    /// <summary>Необязательный рабочий телефон.</summary>
    public string? WorkPhone { get; set; }
    /// <summary>Крупный эмодзи-аватар (если фото не выбрано).</summary>
    public string? AvatarEmoji { get; set; }
    /// <summary>У пользователя есть фото-аватар.</summary>
    public bool HasAvatarPhoto { get; set; }
    /// <summary>Версия/время обновления фото-аватара.</summary>
    public string? AvatarUpdatedAt { get; set; }
    /// <summary>Агрегированный статус присутствия: online / away / offline.</summary>
    public string? Presence { get; set; }
    public string? LastSeenAt { get; set; }
    public int ActiveSessions { get; set; }
}

/// <summary>Профиль пользователя: данные пользователя, его сессии и сведения о клиентской очистке.</summary>
public sealed class UserProfileDto
{
    public UserDto User { get; set; } = new();
    /// <summary>Сессии пользователя. Для чужого профиля заполняется только администратору.</summary>
    public List<SessionDto> Sessions { get; set; } = new();
    /// <summary>Время последней клиентской очистки (по всем сессиям пользователя).</summary>
    public string? LastCleanupAt { get; set; }
    /// <summary>Срок хранения клиентских данных (дней) из конфигурации сервера.</summary>
    public int CleanupRetentionDays { get; set; }
}

/// <summary>Чат или группа.</summary>
public sealed class GroupDto
{
    public long Id { get; set; }
    /// <summary>Название. Для системной группы равно null — клиент показывает локализованную подпись.</summary>
    public string? Name { get; set; }
    /// <summary>Ключ системной группы (например, "general"). Для обычных групп null.</summary>
    public string? SystemKey { get; set; }
    public bool IsSystem { get; set; }
    /// <summary>Приватный диалог двух пользователей (хранится как группа, но показывается отдельным списком).</summary>
    public bool IsPrivate { get; set; }
    /// <summary>Собеседник приватного чата.</summary>
    public long? PrivatePartnerId { get; set; }
    public string? PrivatePartnerName { get; set; }
    public int MemberCount { get; set; }
    public int OnlineCount { get; set; }
    public string? LastMessageAt { get; set; }
    public int UnreadCount { get; set; }
}

/// <summary>Вложение сообщения.</summary>
public sealed class AttachmentDto
{
    public long Id { get; set; }
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public bool IsDirectory { get; set; }
}

/// <summary>Статус доставки/прочтения сообщения конкретным пользователем.</summary>
public sealed class ReceiptDto
{
    public long UserId { get; set; }
    /// <summary>sent / delivered / read.</summary>
    public string Status { get; set; } = "sent";
    public string UpdatedAt { get; set; } = "";
}

/// <summary>Агрегированная реакция на сообщение.</summary>
public sealed class ReactionDto
{
    public string Emoji { get; set; } = "";
    public int Count { get; set; }
    /// <summary>Поставил ли текущий пользователь эту реакцию.</summary>
    public bool Mine { get; set; }
}

/// <summary>Сообщение чата.</summary>
public sealed class MessageDto
{
    public long Id { get; set; }
    public long GroupId { get; set; }
    public long? UserId { get; set; }
    public string? UserName { get; set; }
    /// <summary>text / system / file.</summary>
    public string Kind { get; set; } = "text";
    public string? Text { get; set; }
    /// <summary>Ключ системного события (например, "user_joined").</summary>
    public string? SystemEvent { get; set; }
    public AttachmentDto? Attachment { get; set; }
    public string CreatedAt { get; set; } = "";
    /// <summary>Время последнего редактирования (ISO-8601 UTC); null — сообщение не изменялось.</summary>
    public string? EditedAt { get; set; }
    public List<ReceiptDto>? Receipts { get; set; }
    public List<ReactionDto>? Reactions { get; set; }
    /// <summary>Клиентский идентификатор оптимистичного сообщения (возвращается отправителю в message_new).</summary>
    public string? ClientMessageId { get; set; }
    /// <summary>Агрегированный статус сообщения для отправителя: sent / delivered / read.</summary>
    public string? Status { get; set; }
}

/// <summary>WS-сообщение клиента ack: подтверждение доставки или прочтения сообщения.</summary>
public sealed class AckRequest
{
    public long MessageId { get; set; }
    /// <summary>"delivered" или "read".</summary>
    public string? Status { get; set; }
}

/// <summary>WS-сообщение клиента hello: данные машины для сессии (handshake после welcome).</summary>
public sealed class HelloRequest
{
    public string? ComputerName { get; set; }
    public string? OsVersion { get; set; }
    public string? ClientVersion { get; set; }
    public string? Locale { get; set; }
}

/// <summary>WS-сообщение клиента reaction_toggle: поставить/снять/заменить реакцию.</summary>
public sealed class ReactionToggleRequest
{
    public long MessageId { get; set; }
    public string Emoji { get; set; } = "";
}

/// <summary>Реакция в рассылке reaction_changed: эмодзи, количество и кто поставил.</summary>
public sealed class ReactionGroupDto
{
    public string Emoji { get; set; } = "";
    public int Count { get; set; }
    public List<long> UserIds { get; set; } = new();
}

/// <summary>Начало чанкованной загрузки файла: POST /api/files/uploads.</summary>
public sealed class UploadStartRequest
{
    public long GroupId { get; set; }
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    /// <summary>Ожидаемый SHA-256 файла (64 hex-символа, нижний регистр).</summary>
    public string Sha256 { get; set; } = "";
    /// <summary>true — вложение является архивом папки (клиент упаковывает папки в zip).</summary>
    public bool IsDirectory { get; set; }
    /// <summary>Необязательная подпись к файлу.</summary>
    public string? Text { get; set; }
    public string? ClientMessageId { get; set; }
}

/// <summary>Ответ на начало загрузки: идентификатор, размер чанка и уже принятые байты (для докачки).</summary>
public sealed class UploadStartResponse
{
    public string UploadId { get; set; } = "";
    public int ChunkSize { get; set; }
    public long ReceivedBytes { get; set; }
    /// <summary>Индексы чанков, уже принятых сервером (для докачки после обрыва).</summary>
    public List<int> ReceivedChunks { get; set; } = new();
}

/// <summary>Статус загрузки: какие чанки уже приняты.</summary>
public sealed class UploadStatusResponse
{
    public string UploadId { get; set; } = "";
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public int ChunkSize { get; set; }
    public long ReceivedBytes { get; set; }
    public List<int> ReceivedChunks { get; set; } = new();
}

/// <summary>Ответ на приём чанка.</summary>
public sealed class UploadChunkResponse
{
    public string UploadId { get; set; } = "";
    public int Index { get; set; }
    public long ReceivedBytes { get; set; }
}

/// <summary>Ответ истории сообщений группы (пагинация по beforeId).</summary>
public sealed class HistoryResponse
{
    /// <summary>Сообщения в хронологическом порядке (от старых к новым).</summary>
    public List<MessageDto> Messages { get; set; } = new();
    /// <summary>Есть ли более старые сообщения (для следующей страницы).</summary>
    public bool HasMore { get; set; }
}

/// <summary>WS-сообщение клиента message_send: отправить текст в группу.</summary>
public sealed class MessageSendRequest
{
    public long GroupId { get; set; }
    public string? Text { get; set; }
    public string? ClientMessageId { get; set; }
}

/// <summary>Клиентская сессия (подключённая копия клиента).</summary>
public sealed class SessionDto
{
    public string Id { get; set; } = "";
    public long UserId { get; set; }
    public string? Username { get; set; }
    public string? DisplayName { get; set; }
    public string? ComputerName { get; set; }
    public string? IpAddress { get; set; }
    public string? OsVersion { get; set; }
    public string? ClientVersion { get; set; }
    public string? Locale { get; set; }
    public string ConnectedAt { get; set; } = "";
    public string? LastActivityAt { get; set; }
    public bool IsActive { get; set; }
    public string? LastCleanupAt { get; set; }
}

/// <summary>Результат запуска серверной автоочистки.</summary>
public sealed class ServerCleanupResultDto
{
    public string ExecutedAt { get; set; } = "";
    public int RetentionDays { get; set; }
    /// <summary>Сколько сообщений помечено удалёнными.</summary>
    public int MessagesDeleted { get; set; }
    /// <summary>Сколько записей статусов удалено вместе с сообщениями.</summary>
    public int ReceiptsPurged { get; set; }
    /// <summary>Сколько реакций удалено вместе с сообщениями.</summary>
    public int ReactionsPurged { get; set; }
    /// <summary>Сколько вложений удалено из БД.</summary>
    public int AttachmentsDeleted { get; set; }
    /// <summary>Сколько файлов удалено с диска.</summary>
    public int FilesDeleted { get; set; }
    /// <summary>Сколько байт освобождено на диске.</summary>
    public long BytesFreed { get; set; }
}

/// <summary>Состояние серверной автоочистки: расписание, последний запуск, что будет удалено при следующем.</summary>
public sealed class ServerCleanupStatusDto
{
    public bool Enabled { get; set; }
    public string Schedule { get; set; } = "22:00";
    public int RetentionDays { get; set; }
    public bool CleanupOrphanFiles { get; set; }
    /// <summary>Время следующего запуска (локальное время сервера, ISO-8601).</summary>
    public string? NextRunAt { get; set; }
    /// <summary>Результат последнего запуска (может быть null, если очистка ещё не выполнялась).</summary>
    public ServerCleanupResultDto? LastRun { get; set; }
    /// <summary>Сколько сообщений будет удалено при следующем запуске.</summary>
    public long PendingMessages { get; set; }
    /// <summary>Сколько вложений будет удалено при следующем запуске.</summary>
    public long PendingAttachments { get; set; }
}

/// <summary>Конфигурация клиентской очистки (редактируется в админ-панели).</summary>
public sealed class ClientCleanupConfigDto
{
    public bool Enabled { get; set; } = true;
    public int RetentionDays { get; set; } = 30;
    /// <summary>Список активных категорий (см. CleanupCategories).</summary>
    public List<string> Categories { get; set; } = new(CleanupCategories.All);
    /// <summary>Время ежедневного запуска в формате "HH:mm" (локальное время сервера).</summary>
    public string Schedule { get; set; } = "03:00";
    /// <summary>Досылать пропущенную очистку при подключении клиента.</summary>
    public bool RunWhenClientConnects { get; set; } = true;
}

/// <summary>Команда сервера на очистку клиентских данных (WS-сообщение cleanup_command).</summary>
public sealed class CleanupCommandDto
{
    public string CommandId { get; set; } = "";
    public int RetentionDays { get; set; }
    public List<string> Categories { get; set; } = new();
    public string IssuedAt { get; set; } = "";
}

/// <summary>Отчёт клиента о выполненной очистке (WS-сообщение cleanup_report).</summary>
public sealed class CleanupReportDto
{
    public string CommandId { get; set; } = "";
    public string SessionId { get; set; } = "";
    public string ComputerName { get; set; } = "";
    public string ExecutedAt { get; set; } = "";
    public long FreedBytes { get; set; }
    /// <summary>Количество удалённых объектов по категориям.</summary>
    public Dictionary<string, int> Deleted { get; set; } = new();
    /// <summary>Ошибки (не более 4 КБ суммарно).</summary>
    public List<string> Errors { get; set; } = new();
}

/// <summary>Обновление конфигурации клиентской очистки (WS-сообщение cleanup_config_update).</summary>
public sealed class CleanupConfigUpdateDto
{
    public int RetentionDays { get; set; }
    public List<string> Categories { get; set; } = new();
    public string Schedule { get; set; } = "03:00";
    public bool RunWhenClientConnects { get; set; }
}

/// <summary>Состояние одной сессии по последней команде клиентской очистки (для админ-панели).</summary>
public sealed class ClientCleanupSessionStatusDto
{
    public string SessionId { get; set; } = "";
    public long UserId { get; set; }
    public string? Username { get; set; }
    public string? ComputerName { get; set; }
    public string? IpAddress { get; set; }
    public string? ConnectedAt { get; set; }
    /// <summary>Отчиталась ли сессия о выполнении команды.</summary>
    public bool Reported { get; set; }
    public string? ExecutedAt { get; set; }
    public long? FreedBytes { get; set; }
    public Dictionary<string, int>? Deleted { get; set; }
    public List<string>? Errors { get; set; }
}

/// <summary>Итог последней команды клиентской очистки: кому отправлена, кто отчитался, кто нет.</summary>
public sealed class ClientCleanupCommandStatusDto
{
    public string CommandId { get; set; } = "";
    public string IssuedAt { get; set; } = "";
    public int RetentionDays { get; set; }
    public List<string> Categories { get; set; } = new();
    /// <summary>Идентификатор пользователя, если команда была адресована одному пользователю; null — всем.</summary>
    public long? UserId { get; set; }
    /// <summary>Команда выдана по расписанию (а не вручную).</summary>
    public bool Scheduled { get; set; }
    public int TotalSessions { get; set; }
    public int ReportedSessions { get; set; }
    public int PendingSessions { get; set; }
    public List<ClientCleanupSessionStatusDto> Sessions { get; set; } = new();
}

/// <summary>Сводка для вкладки «Клиентские профили»: конфиг, следующее расписание, последняя команда.</summary>
public sealed class ClientCleanupStatusDto
{
    public ClientCleanupConfigDto Config { get; set; } = new();
    /// <summary>Время следующего запуска по расписанию (локальное время сервера, ISO-8601).</summary>
    public string? NextRunAt { get; set; }
    public ClientCleanupCommandStatusDto? LastCommand { get; set; }
}

/// <summary>Строка таблицы отчётов клиентской очистки (для админ-панели).</summary>
public sealed class ClientCleanupReportViewDto
{
    public long Id { get; set; }
    public string CommandId { get; set; } = "";
    public long? UserId { get; set; }
    public string? Username { get; set; }
    public string? SessionId { get; set; }
    public string? ComputerName { get; set; }
    public string ExecutedAt { get; set; } = "";
    public string ReceivedAt { get; set; } = "";
    public long FreedBytes { get; set; }
    public Dictionary<string, int> Deleted { get; set; } = new();
    public List<string> Errors { get; set; } = new();
}

/// <summary>Результат импорта ZIP-архива с данными сервера.</summary>
public sealed class ImportResultDto
{
    public string ImportedAt { get; set; } = "";
    /// <summary>Время экспорта исходного архива.</summary>
    public string ExportedAt { get; set; } = "";
    /// <summary>Сколько строк импортировано по таблицам.</summary>
    public Dictionary<string, int> Tables { get; set; } = new();
    /// <summary>Сколько файлов вложений восстановлено.</summary>
    public int Files { get; set; }
}

/// <summary>Ответ сервера на проверку обновлений клиента.</summary>
public sealed class UpdateCheckResponse
{
    public bool UpdateAvailable { get; set; }
    public bool ForceUpdate { get; set; }
    public string? Version { get; set; }
    public string? MinVersion { get; set; }
    public string? Filename { get; set; }
    public string? Sha256 { get; set; }
    public long Size { get; set; }
    public string? ReleasedAt { get; set; }
    public string? Changelog { get; set; }
}

/// <summary>Манифест опубликованного обновления (data/updates/manifest.json).</summary>
public sealed class UpdateManifest
{
    public string Version { get; set; } = "";
    public string MinVersion { get; set; } = "";
    public string Filename { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
    public string ReleasedAt { get; set; } = "";
    public string? ChangelogRu { get; set; }
    public string? ChangelogEn { get; set; }
    public int ProtocolVersion { get; set; } = Protocol.Version;
}

/// <summary>Стандартный ответ API с ошибкой: код и ключ локализации.</summary>
public sealed class ApiErrorResponse
{
    public string Error { get; set; } = "";
    public string? Message { get; set; }
    public object? Details { get; set; }
}
