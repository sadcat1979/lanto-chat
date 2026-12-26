using Dapper;

namespace LantoChat.Server.Storage;

/// <summary>Строка таблицы messages.</summary>
public sealed class MessageRow
{
    public long Id { get; set; }
    public long GroupId { get; set; }
    public long? UserId { get; set; }
    public string Kind { get; set; } = "text";
    public string? Text { get; set; }
    public string? SystemEvent { get; set; }
    public long? AttachmentId { get; set; }
    public string CreatedAt { get; set; } = "";
    public string? EditedAt { get; set; }
    public string? DeletedAt { get; set; }
}

/// <summary>Репозиторий сообщений (таблица messages).</summary>
public sealed class MessageRepository
{
    private readonly Database _db;

    public MessageRepository(Database db) => _db = db;

    /// <summary>Вставить сообщение и вернуть его идентификатор.</summary>
    public async Task<long> InsertAsync(MessageRow row, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            @"INSERT INTO messages (group_id, user_id, kind, text, system_event, attachment_id, created_at)
              VALUES (@GroupId, @UserId, @Kind, @Text, @SystemEvent, @AttachmentId, @CreatedAt);
              SELECT last_insert_rowid();",
            row, cancellationToken: ct));
    }

    /// <summary>Получить сообщение по идентификатору.</summary>
    public async Task<MessageRow?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<MessageRow>(
            new CommandDefinition("SELECT * FROM messages WHERE id = @Id", new { Id = id }, cancellationToken: ct));
    }

    /// <summary>
    /// История группы: до limit последних неудалённых сообщений старше beforeId (по убыванию id).
    /// Возвращает в порядке убывания id — вызывающий код разворачивает список.
    /// </summary>
    public async Task<List<MessageRow>> GetHistoryDescAsync(long groupId, long? beforeId, int limit, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<MessageRow>(new CommandDefinition(
            @"SELECT * FROM messages
              WHERE group_id = @GroupId
                AND deleted_at IS NULL
                AND (@BeforeId IS NULL OR id < @BeforeId)
              ORDER BY id DESC
              LIMIT @Limit",
            new { GroupId = groupId, BeforeId = beforeId, Limit = limit },
            cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>Удалить (мягко) сообщения группы старше указанного времени. Возвращает количество затронутых строк.</summary>
    public async Task<int> SoftDeleteOlderThanAsync(string cutoffIso, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE messages SET deleted_at = @Now WHERE deleted_at IS NULL AND created_at < @Cutoff",
            new { Now = TimeUtil.NowIso(), Cutoff = cutoffIso }, cancellationToken: ct));
    }
}
