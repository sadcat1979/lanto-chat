using Dapper;

namespace LantoChat.Server.Storage;

/// <summary>Репозиторий групп и участников (таблицы groups, group_members).</summary>
public sealed class GroupRepository
{
    private readonly Database _db;

    public GroupRepository(Database db) => _db = db;

    /// <summary>Найти группу по идентификатору.</summary>
    public async Task<GroupRow?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<GroupRow>(
            new CommandDefinition("SELECT * FROM groups WHERE id = @Id", new { Id = id }, cancellationToken: ct));
    }

    /// <summary>Найти группу по системному ключу (например, "general").</summary>
    public async Task<GroupRow?> GetBySystemKeyAsync(string systemKey, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<GroupRow>(
            new CommandDefinition("SELECT * FROM groups WHERE system_key = @Key", new { Key = systemKey }, cancellationToken: ct));
    }

    /// <summary>Создать группу и вернуть её идентификатор.</summary>
    public async Task<long> CreateAsync(string? name, string? systemKey, bool isSystem, long? createdBy, string createdAt, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            @"INSERT INTO groups (name, system_key, is_system, created_by, created_at)
              VALUES (@Name, @SystemKey, @IsSystem, @CreatedBy, @CreatedAt);
              SELECT last_insert_rowid();",
            new { Name = name, SystemKey = systemKey, IsSystem = isSystem ? 1 : 0, CreatedBy = createdBy, CreatedAt = createdAt },
            cancellationToken: ct));
    }

    /// <summary>Создать приватный диалог двух пользователей (группа + запись private_chats + два участника).</summary>
    public async Task<long> CreatePrivateAsync(long userLow, long userHigh, long createdBy, string createdAt, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        var groupId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            @"INSERT INTO groups (name, system_key, is_system, is_private, created_by, created_at)
              VALUES (NULL, NULL, 0, 1, @CreatedBy, @CreatedAt);
              SELECT last_insert_rowid();",
            new { CreatedBy = createdBy, CreatedAt = createdAt }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO private_chats (group_id, user_low, user_high, created_at) VALUES (@GroupId, @Low, @High, @CreatedAt)",
            new { GroupId = groupId, Low = userLow, High = userHigh, CreatedAt = createdAt }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(
            @"INSERT OR IGNORE INTO group_members (group_id, user_id, joined_at)
              VALUES (@GroupId, @Low, @CreatedAt), (@GroupId, @High, @CreatedAt)",
            new { GroupId = groupId, Low = userLow, High = userHigh, CreatedAt = createdAt }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return groupId;
    }

    /// <summary>Найти существующий приватный диалог пары пользователей.</summary>
    public async Task<GroupRow?> GetPrivateByUsersAsync(long userLow, long userHigh, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<GroupRow>(new CommandDefinition(
            @"SELECT g.* FROM groups g
              JOIN private_chats pc ON pc.group_id = g.id
              WHERE pc.user_low = @Low AND pc.user_high = @High",
            new { Low = userLow, High = userHigh }, cancellationToken: ct));
    }

    /// <summary>Скрыть приватный диалог в списке пользователя (без удаления истории).</summary>
    public async Task SetPrivateHiddenAsync(long userId, long groupId, bool hidden, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            @"INSERT INTO user_private_state (user_id, group_id, hidden, updated_at)
              VALUES (@UserId, @GroupId, @Hidden, @Now)
              ON CONFLICT(user_id, group_id) DO UPDATE SET hidden = excluded.hidden, updated_at = excluded.updated_at",
            new { UserId = userId, GroupId = groupId, Hidden = hidden ? 1 : 0, Now = TimeUtil.NowIso() },
            cancellationToken: ct));
    }

    /// <summary>Добавить участника в группу (повторное добавление игнорируется).</summary>
    public async Task<bool> AddMemberAsync(long groupId, long userId, string joinedAt, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var affected = await conn.ExecuteAsync(new CommandDefinition(
            "INSERT OR IGNORE INTO group_members (group_id, user_id, joined_at) VALUES (@GroupId, @UserId, @JoinedAt)",
            new { GroupId = groupId, UserId = userId, JoinedAt = joinedAt }, cancellationToken: ct));
        return affected > 0;
    }

    /// <summary>Удалить участника из группы. Возвращает true, если участник был удалён.</summary>
    public async Task<bool> RemoveMemberAsync(long groupId, long userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var affected = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM group_members WHERE group_id = @GroupId AND user_id = @UserId",
            new { GroupId = groupId, UserId = userId }, cancellationToken: ct));
        return affected > 0;
    }

    /// <summary>Состоит ли пользователь в группе.</summary>
    public async Task<bool> IsMemberAsync(long groupId, long userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM group_members WHERE group_id = @GroupId AND user_id = @UserId",
            new { GroupId = groupId, UserId = userId }, cancellationToken: ct)) > 0;
    }

    /// <summary>Идентификаторы участников группы.</summary>
    public async Task<List<long>> GetMemberIdsAsync(long groupId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var ids = await conn.QueryAsync<long>(new CommandDefinition(
            "SELECT user_id FROM group_members WHERE group_id = @GroupId", new { GroupId = groupId }, cancellationToken: ct));
        return ids.ToList();
    }

    /// <summary>Количество участников группы.</summary>
    public async Task<int> CountMembersAsync(long groupId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM group_members WHERE group_id = @GroupId", new { GroupId = groupId }, cancellationToken: ct));
    }

    /// <summary>
    /// Список групп пользователя с агрегатами. Системная группа всегда первая,
    /// остальные — по названию без учёта регистра.
    /// </summary>
    public async Task<List<GroupListRow>> ListForUserAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<GroupListRow>(new CommandDefinition(
            @"SELECT g.id, g.name, g.system_key, g.is_system, g.is_private,
                     (SELECT COUNT(*) FROM group_members gm2 WHERE gm2.group_id = g.id) AS member_count,
                     0 AS online_count,
                     (SELECT MAX(m.created_at) FROM messages m WHERE m.group_id = g.id AND m.deleted_at IS NULL) AS last_message_at
              FROM groups g
              JOIN group_members gm ON gm.group_id = g.id AND gm.user_id = @UserId
              LEFT JOIN user_private_state ups ON ups.group_id = g.id AND ups.user_id = @UserId
              WHERE g.is_private = 0 OR ups.hidden IS NULL OR ups.hidden = 0
              ORDER BY g.is_private ASC, g.is_system DESC, g.name COLLATE NOCASE ASC",
            new { UserId = userId }, cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>Переименовать группу.</summary>
    public async Task UpdateNameAsync(long groupId, string name, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE groups SET name = @Name WHERE id = @Id", new { Name = name, Id = groupId }, cancellationToken: ct));
    }

    /// <summary>Удалить группу (участники и сообщения удаляются каскадно).</summary>
    public async Task DeleteAsync(long groupId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM groups WHERE id = @Id", new { Id = groupId }, cancellationToken: ct));
    }
}
