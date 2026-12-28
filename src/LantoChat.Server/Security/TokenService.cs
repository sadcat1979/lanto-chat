using System.Security.Cryptography;
using System.Text;
using Dapper;
using LantoChat.Server.Models;
using LantoChat.Server.Storage;

namespace LantoChat.Server.Security;

/// <summary>
/// Выдача и проверка токенов доступа. В БД хранится только SHA-256 хеш токена,
/// поэтому утечка базы не даёт готовых токенов. Токен можно отозвать (logout).
/// </summary>
public sealed class TokenService
{
    private readonly Database _db;
    private readonly int _ttlDays;

    public TokenService(Database db, AuthSection config)
    {
        _db = db;
        _ttlDays = Math.Max(1, config.TokenTtlDays);
    }

    /// <summary>Выдать новый токен пользователю и сохранить его хеш в БД.</summary>
    public async Task<string> IssueAsync(long userId, CancellationToken ct = default)
    {
        var token = GenerateToken();
        var hash = HashToken(token);
        var now = DateTime.UtcNow;

        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            @"INSERT INTO tokens (token_hash, user_id, created_at, expires_at)
              VALUES (@Hash, @UserId, @CreatedAt, @ExpiresAt)",
            new
            {
                Hash = hash,
                UserId = userId,
                CreatedAt = TimeUtil.ToIso(now),
                ExpiresAt = TimeUtil.ToIso(now.AddDays(_ttlDays))
            },
            cancellationToken: ct));
        return token;
    }

    /// <summary>Проверить токен и вернуть пользователя. null — токен неизвестен, отозван или истёк.</summary>
    public async Task<UserRow?> ValidateAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var hash = HashToken(token);

        await using var conn = await _db.OpenAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<UserRow>(new CommandDefinition(
            @"SELECT u.*
              FROM tokens t
              JOIN users u ON u.id = t.user_id
              WHERE t.token_hash = @Hash
                AND t.revoked_at IS NULL
                AND t.expires_at > @Now",
            new { Hash = hash, Now = TimeUtil.NowIso() },
            cancellationToken: ct));
    }

    /// <summary>Отозвать токен (выход из системы).</summary>
    public async Task RevokeAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE tokens SET revoked_at = @Now WHERE token_hash = @Hash AND revoked_at IS NULL",
            new { Now = TimeUtil.NowIso(), Hash = HashToken(token) },
            cancellationToken: ct));
    }

    /// <summary>Отозвать все токены пользователя (например, при смене пароля или блокировке).</summary>
    public async Task RevokeAllForUserAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE tokens SET revoked_at = @Now WHERE user_id = @UserId AND revoked_at IS NULL",
            new { Now = TimeUtil.NowIso(), UserId = userId },
            cancellationToken: ct));
    }

    /// <summary>Отозвать все токены пользователя, кроме текущего (смена собственного пароля).</summary>
    public async Task RevokeAllExceptAsync(long userId, string? tokenToKeep, CancellationToken ct = default)
    {
        var keepHash = string.IsNullOrWhiteSpace(tokenToKeep) ? null : HashToken(tokenToKeep);
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            @"UPDATE tokens SET revoked_at = @Now
              WHERE user_id = @UserId AND revoked_at IS NULL
                AND (@KeepHash IS NULL OR token_hash <> @KeepHash)",
            new { Now = TimeUtil.NowIso(), UserId = userId, KeepHash = keepHash }, cancellationToken: ct));
    }

    /// <summary>Сгенерировать криптографически стойкий токен (32 байта, base64url).</summary>
    private static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    /// <summary>SHA-256 хеш токена в hex-виде.</summary>
    public static string HashToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
