using Dapper;

namespace LantoChat.Server.Storage;

/// <summary>Строка таблицы client_cleanup_reports (отчёт клиента о выполненной очистке).</summary>
public sealed class ClientCleanupReportRow
{
    public long Id { get; set; }
    public string CommandId { get; set; } = "";
    public long? UserId { get; set; }
    public string? Username { get; set; }
    public string? SessionId { get; set; }
    public string? ComputerName { get; set; }
    public string ExecutedAt { get; set; } = "";
    public long FreedBytes { get; set; }
    public string? DeletedJson { get; set; }
    public string? ErrorsJson { get; set; }
    public string ReceivedAt { get; set; } = "";
}

/// <summary>Репозиторий отчётов клиентской очистки (таблица client_cleanup_reports).</summary>
public sealed class ClientCleanupRepository
{
    private readonly Database _db;

    public ClientCleanupRepository(Database db) => _db = db;

    /// <summary>
    /// Сохранить отчёт. Идемпотентно по паре (command_id, session_id):
    /// повторный отчёт той же сессии по той же команде перезаписывает предыдущий.
    /// </summary>
    public async Task UpsertReportAsync(ClientCleanupReportRow row, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            @"INSERT INTO client_cleanup_reports
                  (command_id, user_id, session_id, computer_name, executed_at, freed_bytes, deleted_json, errors_json, received_at)
              VALUES (@CommandId, @UserId, @SessionId, @ComputerName, @ExecutedAt, @FreedBytes, @DeletedJson, @ErrorsJson, @ReceivedAt)
              ON CONFLICT(command_id, session_id) DO UPDATE SET
                  user_id = excluded.user_id,
                  computer_name = excluded.computer_name,
                  executed_at = excluded.executed_at,
                  freed_bytes = excluded.freed_bytes,
                  deleted_json = excluded.deleted_json,
                  errors_json = excluded.errors_json,
                  received_at = excluded.received_at",
            row, cancellationToken: ct));
    }

    /// <summary>Все отчёты по команде (для сводки: кто отчитался).</summary>
    public async Task<List<ClientCleanupReportRow>> GetByCommandAsync(string commandId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<ClientCleanupReportRow>(new CommandDefinition(
            @"SELECT r.*, u.username AS Username
              FROM client_cleanup_reports r
              LEFT JOIN users u ON u.id = r.user_id
              WHERE r.command_id = @CommandId
              ORDER BY r.received_at DESC",
            new { CommandId = commandId }, cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>Отчёт конкретной сессии по конкретной команде (для идемпотентной досылки).</summary>
    public async Task<ClientCleanupReportRow?> GetByCommandAndSessionAsync(string commandId, string sessionId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<ClientCleanupReportRow>(new CommandDefinition(
            "SELECT * FROM client_cleanup_reports WHERE command_id = @CommandId AND session_id = @SessionId",
            new { CommandId = commandId, SessionId = sessionId }, cancellationToken: ct));
    }

    /// <summary>Последние отчёты (все команды или только указанная), для таблицы в админ-панели.</summary>
    public async Task<List<ClientCleanupReportRow>> GetReportsAsync(string? commandId, int limit, CancellationToken ct = default)
    {
        if (limit <= 0) limit = 100;
        if (limit > 500) limit = 500;

        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<ClientCleanupReportRow>(new CommandDefinition(
            @"SELECT r.*, u.username AS Username
              FROM client_cleanup_reports r
              LEFT JOIN users u ON u.id = r.user_id
              WHERE (@CommandId IS NULL OR r.command_id = @CommandId)
              ORDER BY r.received_at DESC
              LIMIT @Limit",
            new { CommandId = commandId, Limit = limit }, cancellationToken: ct));
        return rows.ToList();
    }
}
