using Dapper;

namespace LantoChat.Server.Storage;

/// <summary>Хранилище служебных настроек сервера (таблица server_settings, ключ-значение).</summary>
public sealed class ServerSettingsRepository
{
    private readonly Database _db;

    public ServerSettingsRepository(Database db) => _db = db;

    /// <summary>Прочитать значение по ключу (null, если ключа нет).</summary>
    public async Task<string?> GetAsync(string key, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT value FROM server_settings WHERE key = @Key", new { Key = key }, cancellationToken: ct));
    }

    /// <summary>Записать значение (вставка или обновление).</summary>
    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            @"INSERT INTO server_settings (key, value) VALUES (@Key, @Value)
              ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            new { Key = key, Value = value }, cancellationToken: ct));
    }
}
