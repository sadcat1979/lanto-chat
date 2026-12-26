using Dapper;

namespace LantoChat.Server.Storage;

/// <summary>Строка таблицы message_receipts.</summary>
public sealed class ReceiptRow
{
    public long MessageId { get; set; }
    public long UserId { get; set; }
    public string Status { get; set; } = "sent";
    public string UpdatedAt { get; set; } = "";
}

/// <summary>Агрегат непрочитанных по группе (для unread_changed и списка групп).</summary>
public sealed class UnreadRow
{
    public long GroupId { get; set; }
    public int Count { get; set; }
}

/// <summary>Репозиторий статусов доставки/прочтения сообщений (таблица message_receipts).</summary>
public sealed class ReceiptRepository
{
    private readonly Database _db;

    public ReceiptRepository(Database db) => _db = db;

    /// <summary>Создать записи статусов для всех участников группы одним пакетом.</summary>
    public async Task InsertBatchAsync(IReadOnlyList<ReceiptRow> receipts, CancellationToken ct = default)
    {
        if (receipts.Count == 0) return;
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var r in receipts)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                @"INSERT OR IGNORE INTO message_receipts (message_id, user_id, status, updated_at)
                  VALUES (@MessageId, @UserId, @Status, @UpdatedAt)",
                r, transaction: tx, cancellationToken: ct));
        }
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Повысить статус (sent → delivered → read). Понижение невозможно.
    /// Возвращает true, если статус был изменён.
    /// </summary>
    public async Task<bool> UpsertStatusAsync(long messageId, long userId, string status, string updatedAt, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var affected = await conn.ExecuteAsync(new CommandDefinition(
            @"UPDATE message_receipts
              SET status = @Status, updated_at = @UpdatedAt
              WHERE message_id = @MessageId
                AND user_id = @UserId
                AND (CASE status WHEN 'sent' THEN 0 WHEN 'delivered' THEN 1 ELSE 2 END)
                  < (CASE @Status WHEN 'sent' THEN 0 WHEN 'delivered' THEN 1 ELSE 2 END)",
            new { Status = status, UpdatedAt = updatedAt, MessageId = messageId, UserId = userId },
            cancellationToken: ct));
        return affected > 0;
    }

    /// <summary>Все статусы одного сообщения.</summary>
    public async Task<List<ReceiptRow>> GetForMessageAsync(long messageId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<ReceiptRow>(new CommandDefinition(
            "SELECT * FROM message_receipts WHERE message_id = @MessageId ORDER BY user_id", new { MessageId = messageId }, cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>Количество непрочитанных сообщений пользователя в группе.</summary>
    public async Task<int> CountUnreadAsync(long userId, long groupId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            @"SELECT COUNT(*)
              FROM message_receipts r
              JOIN messages m ON m.id = r.message_id
              WHERE r.user_id = @UserId
                AND r.status != 'read'
                AND m.deleted_at IS NULL
                AND m.group_id = @GroupId",
            new { UserId = userId, GroupId = groupId }, cancellationToken: ct));
    }

    /// <summary>Количество непрочитанных сообщений пользователя по всем группам.</summary>
    public async Task<Dictionary<long, int>> CountUnreadByUserAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<UnreadRow>(new CommandDefinition(
            @"SELECT m.group_id AS GroupId, COUNT(*) AS Count
              FROM message_receipts r
              JOIN messages m ON m.id = r.message_id
              WHERE r.user_id = @UserId
                AND r.status != 'read'
                AND m.deleted_at IS NULL
              GROUP BY m.group_id",
            new { UserId = userId }, cancellationToken: ct));
        return rows.ToDictionary(r => r.GroupId, r => r.Count);
    }

    /// <summary>Удалить статусы сообщения (используется при автоочистке).</summary>
    public async Task<int> DeleteForMessageAsync(long messageId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM message_receipts WHERE message_id = @MessageId", new { MessageId = messageId }, cancellationToken: ct));
    }
}
