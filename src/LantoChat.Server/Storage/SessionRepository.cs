using Dapper;

namespace LantoChat.Server.Storage;

/// <summary>Строка таблицы sessions.</summary>
public sealed class SessionRow
{
    public string Id { get; set; } = "";
    public long UserId { get; set; }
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

/// <summary>Репозиторий клиентских сессий (таблица sessions).</summary>
public sealed class SessionRepository
{
    private readonly Database _db;

    public SessionRepository(Database db) => _db = db;

    /// <summary>Создать новую активную сессию.</summary>
    public async Task CreateAsync(SessionRow s, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            @"INSERT INTO sessions (id, user_id, computer_name, ip_address, os_version, client_version, locale,
                                   connected_at, last_activity_at, is_active, last_cleanup_at)
              VALUES (@Id, @UserId, @ComputerName, @IpAddress, @OsVersion, @ClientVersion, @Locale,
                      @ConnectedAt, @LastActivityAt, @IsActive, @LastCleanupAt)",
            new
            {
                s.Id, s.UserId, s.ComputerName, s.IpAddress, s.OsVersion, s.ClientVersion, s.Locale,
                s.ConnectedAt, s.LastActivityAt, IsActive = s.IsActive ? 1 : 0, s.LastCleanupAt
            },
            cancellationToken: ct));
    }

    /// <summary>Найти сессию по идентификатору.</summary>
    public async Task<SessionRow?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<SessionRow>(new CommandDefinition(
            "SELECT * FROM sessions WHERE id = @Id", new { Id = id }, cancellationToken: ct));
    }

    /// <summary>Количество активных сессий пользователя.</summary>
    public async Task<int> GetActiveCountAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM sessions WHERE user_id = @UserId AND is_active = 1", new { UserId = userId }, cancellationToken: ct));
    }

    /// <summary>Активные сессии пользователя.</summary>
    public async Task<List<SessionRow>> GetActiveByUserIdAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<SessionRow>(new CommandDefinition(
            "SELECT * FROM sessions WHERE user_id = @UserId AND is_active = 1", new { UserId = userId }, cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>Все активные сессии (или активные сессии одного пользователя).</summary>
    public async Task<List<SessionRow>> GetActiveAsync(long? userId = null, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<SessionRow>(new CommandDefinition(
            "SELECT * FROM sessions WHERE is_active = 1 AND (@UserId IS NULL OR user_id = @UserId) ORDER BY connected_at DESC",
            new { UserId = userId }, cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>Сессии пользователя (активные или все).</summary>
    public async Task<List<SessionRow>> GetByUserAsync(long userId, bool includeInactive, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<SessionRow>(new CommandDefinition(
            @"SELECT * FROM sessions
              WHERE user_id = @UserId AND (@IncludeInactive = 1 OR is_active = 1)
              ORDER BY connected_at DESC",
            new { UserId = userId, IncludeInactive = includeInactive ? 1 : 0 }, cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>Все сессии (активные или все), при необходимости — одного пользователя.</summary>
    public async Task<List<SessionRow>> GetAllAsync(long? userId, bool includeInactive, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<SessionRow>(new CommandDefinition(
            @"SELECT * FROM sessions
              WHERE (@IncludeInactive = 1 OR is_active = 1)
                AND (@UserId IS NULL OR user_id = @UserId)
              ORDER BY is_active DESC, connected_at DESC",
            new { UserId = userId, IncludeInactive = includeInactive ? 1 : 0 }, cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>Время последней клиентской очистки пользователя (максимум по его сессиям).</summary>
    public async Task<string?> GetLastCleanupAtAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT MAX(last_cleanup_at) FROM sessions WHERE user_id = @UserId", new { UserId = userId }, cancellationToken: ct));
    }

    /// <summary>Идентификаторы пользователей, у которых есть хотя бы одна активная сессия.</summary>
    public async Task<List<long>> GetActiveUserIdsAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var ids = await conn.QueryAsync<long>(new CommandDefinition(
            "SELECT DISTINCT user_id FROM sessions WHERE is_active = 1", cancellationToken: ct));
        return ids.ToList();
    }

    /// <summary>Обновить время последней активности сессии (heartbeat).</summary>
    public async Task TouchActivityAsync(string id, string at, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sessions SET last_activity_at = @At WHERE id = @Id AND is_active = 1", new { At = at, Id = id }, cancellationToken: ct));
    }

    /// <summary>Обновить данные машины/клиента для сессии (handshake hello).</summary>
    public async Task UpdateMachineInfoAsync(string id, string? computerName, string? osVersion, string? clientVersion, string? locale, string? ip, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            @"UPDATE sessions
              SET computer_name = @ComputerName, os_version = @OsVersion, client_version = @ClientVersion,
                  locale = @Locale, ip_address = COALESCE(@Ip, ip_address)
              WHERE id = @Id",
            new { ComputerName = computerName, OsVersion = osVersion, ClientVersion = clientVersion, Locale = locale, Ip = ip, Id = id },
            cancellationToken: ct));
    }

    /// <summary>Пометить сессию неактивной.</summary>
    public async Task DeactivateAsync(string id, string at, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sessions SET is_active = 0, last_activity_at = COALESCE(last_activity_at, @At) WHERE id = @Id AND is_active = 1",
            new { At = at, Id = id }, cancellationToken: ct));
    }

    /// <summary>Пометить неактивными все сессии (вызывается при старте сервера: живых соединений ещё нет).</summary>
    public async Task DeactivateAllAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("UPDATE sessions SET is_active = 0 WHERE is_active = 1", cancellationToken: ct));
    }

    /// <summary>Зафиксировать время последней клиентской очистки сессии.</summary>
    public async Task SetLastCleanupAsync(string id, string at, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sessions SET last_cleanup_at = @At WHERE id = @Id", new { At = at, Id = id }, cancellationToken: ct));
    }
}
