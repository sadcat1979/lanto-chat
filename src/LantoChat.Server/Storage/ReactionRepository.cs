using Dapper;

namespace LantoChat.Server.Storage;

/// <summary>Строка таблицы reactions.</summary>
public sealed class ReactionRow
{
    public long MessageId { get; set; }
    public long UserId { get; set; }
    public string Emoji { get; set; } = "";
    public string CreatedAt { get; set; } = "";
}

/// <summary>
/// Репозиторий реакций (таблица reactions). Один пользователь может поставить
/// только одну реакцию на сообщение: PRIMARY KEY (message_id, user_id).
/// </summary>
public sealed class ReactionRepository
{
    private readonly Database _db;

    public ReactionRepository(Database db) => _db = db;

    /// <summary>
    /// Переключить реакцию пользователя на сообщение:
    /// та же реакция — снять; другая — заменить; нет реакции — поставить.
    /// Возвращает true, если реакция в итоге присутствует.
    /// </summary>
    public async Task<bool> ToggleAsync(long messageId, long userId, string emoji, string now, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var existing = await conn.QueryFirstOrDefaultAsync<string?>(new CommandDefinition(
            "SELECT emoji FROM reactions WHERE message_id = @MessageId AND user_id = @UserId",
            new { MessageId = messageId, UserId = userId }, transaction: tx, cancellationToken: ct));

        bool present;
        if (existing is null)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "INSERT INTO reactions (message_id, user_id, emoji, created_at) VALUES (@MessageId, @UserId, @Emoji, @Now)",
                new { MessageId = messageId, UserId = userId, Emoji = emoji, Now = now }, transaction: tx, cancellationToken: ct));
            present = true;
        }
        else if (existing == emoji)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "DELETE FROM reactions WHERE message_id = @MessageId AND user_id = @UserId",
                new { MessageId = messageId, UserId = userId }, transaction: tx, cancellationToken: ct));
            present = false;
        }
        else
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE reactions SET emoji = @Emoji, created_at = @Now WHERE message_id = @MessageId AND user_id = @UserId",
                new { Emoji = emoji, Now = now, MessageId = messageId, UserId = userId }, transaction: tx, cancellationToken: ct));
            present = true;
        }

        await tx.CommitAsync(ct);
        return present;
    }

    /// <summary>Все реакции сообщения.</summary>
    public async Task<List<ReactionRow>> GetForMessageAsync(long messageId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<ReactionRow>(new CommandDefinition(
            "SELECT * FROM reactions WHERE message_id = @MessageId ORDER BY created_at, user_id",
            new { MessageId = messageId }, cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>Удалить реакции сообщения (используется при автоочистке).</summary>
    public async Task<int> DeleteForMessageAsync(long messageId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM reactions WHERE message_id = @MessageId", new { MessageId = messageId }, cancellationToken: ct));
    }
}
