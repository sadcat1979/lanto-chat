using Dapper;

namespace LantoChat.Server.Storage;

/// <summary>SQL-операции серверной автоочистки (сообщения, статусы, реакции, вложения).</summary>
public sealed class CleanupRepository
{
    private readonly Database _db;

    public CleanupRepository(Database db) => _db = db;

    /// <summary>Сколько неудалённых сообщений старше cutoff будет затронуто.</summary>
    public async Task<long> CountMessagesOlderThanAsync(string cutoffIso, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT COUNT(*) FROM messages WHERE deleted_at IS NULL AND created_at < @Cutoff",
            new { Cutoff = cutoffIso }, cancellationToken: ct));
    }

    /// <summary>
    /// Сколько вложений старше cutoff будет удалено при следующем запуске.
    /// Учитываем, что сообщения старше cutoff в этом же запуске будут удалены:
    /// вложение остаётся только если на него ссылается живое и не устаревшее сообщение.
    /// </summary>
    public async Task<long> CountExpiredAttachmentsAsync(string cutoffIso, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            @"SELECT COUNT(*) FROM attachments a
              WHERE a.created_at < @Cutoff
                AND NOT EXISTS (
                    SELECT 1 FROM messages m
                    WHERE m.attachment_id = a.id AND m.deleted_at IS NULL AND m.created_at >= @Cutoff)",
            new { Cutoff = cutoffIso }, cancellationToken: ct));
    }

    /// <summary>Мягко удалить сообщения старше cutoff.</summary>
    public async Task<int> SoftDeleteMessagesOlderThanAsync(string cutoffIso, string nowIso, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE messages SET deleted_at = @Now WHERE deleted_at IS NULL AND created_at < @Cutoff",
            new { Now = nowIso, Cutoff = cutoffIso }, cancellationToken: ct));
    }

    /// <summary>Удалить статусы доставки/прочтения у мягко удалённых сообщений.</summary>
    public async Task<int> PurgeReceiptsOfDeletedAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM message_receipts WHERE message_id IN (SELECT id FROM messages WHERE deleted_at IS NOT NULL)",
            cancellationToken: ct));
    }

    /// <summary>Удалить реакции у мягко удалённых сообщений.</summary>
    public async Task<int> PurgeReactionsOfDeletedAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM reactions WHERE message_id IN (SELECT id FROM messages WHERE deleted_at IS NOT NULL)",
            cancellationToken: ct));
    }

    /// <summary>Удалить вложения старше cutoff, на которые не ссылается ни одно живое сообщение.</summary>
    public async Task<int> DeleteExpiredAttachmentsAsync(string cutoffIso, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            @"DELETE FROM attachments
              WHERE created_at < @Cutoff
                AND NOT EXISTS (SELECT 1 FROM messages m WHERE m.attachment_id = attachments.id AND m.deleted_at IS NULL)",
            new { Cutoff = cutoffIso }, cancellationToken: ct));
    }

    /// <summary>Пути всех файлов, на которые ещё ссылаются вложения в БД.</summary>
    public async Task<HashSet<string>> GetReferencedStoredPathsAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var paths = await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT DISTINCT stored_path FROM attachments", cancellationToken: ct));
        return new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
    }
}
