using Dapper;

namespace LantoChat.Server.Storage;

/// <summary>Репозиторий пользователей (таблица users).</summary>
public sealed class UserRepository
{
    private readonly Database _db;

    public UserRepository(Database db) => _db = db;

    /// <summary>Общее количество пользователей (нужно для определения первого администратора).</summary>
    public async Task<int> CountAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM users", cancellationToken: ct));
    }

    /// <summary>Найти пользователя по идентификатору.</summary>
    public async Task<UserRow?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<UserRow>(
            new CommandDefinition("SELECT * FROM users WHERE id = @Id", new { Id = id }, cancellationToken: ct));
    }

    /// <summary>Найти пользователя по логину (регистронезависимо).</summary>
    public async Task<UserRow?> GetByUsernameAsync(string username, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<UserRow>(
            new CommandDefinition("SELECT * FROM users WHERE username = @Username", new { Username = username }, cancellationToken: ct));
    }

    /// <summary>Создать пользователя и вернуть его идентификатор.</summary>
    public async Task<long> CreateAsync(string username, string displayName, string passwordHash, string role, string createdAt, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            @"INSERT INTO users (username, display_name, password_hash, role, created_at)
              VALUES (@Username, @DisplayName, @PasswordHash, @Role, @CreatedAt);
              SELECT last_insert_rowid();",
            new { Username = username, DisplayName = displayName, PasswordHash = passwordHash, Role = role, CreatedAt = createdAt },
            cancellationToken: ct));
    }

    /// <summary>Список всех пользователей (для выбора собеседников и админ-панели).</summary>
    public async Task<List<UserRow>> ListAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<UserRow>(
            new CommandDefinition("SELECT * FROM users ORDER BY display_name COLLATE NOCASE, username COLLATE NOCASE", cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>Обновить время последней активности пользователя.</summary>
    public async Task UpdateLastSeenAsync(long id, string at, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE users SET last_seen_at = @At WHERE id = @Id", new { At = at, Id = id }, cancellationToken: ct));
    }

    /// <summary>
    /// Обновить данные пользователя (админ-панель): логин, отображаемое имя, роль, пароль.
    /// Пустые (null) значения не изменяются.
    /// </summary>
    public async Task UpdateAsync(long id, string? username, string? displayName, string? role, string? passwordHash, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            @"UPDATE users SET
                username = COALESCE(@Username, username),
                display_name = COALESCE(@DisplayName, display_name),
                role = COALESCE(@Role, role),
                password_hash = COALESCE(@PasswordHash, password_hash)
              WHERE id = @Id",
            new { Id = id, Username = username, DisplayName = displayName, Role = role, PasswordHash = passwordHash },
            cancellationToken: ct));
    }
}
