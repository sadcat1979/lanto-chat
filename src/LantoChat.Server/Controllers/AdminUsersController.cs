using LantoChat.Server.Api;
using LantoChat.Server.Security;
using LantoChat.Server.Services;
using LantoChat.Server.Storage;
using LantoChat.Server.WebSockets;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Controllers;

/// <summary>
/// Управление пользователями из админ-панели: создание учётных записей,
/// изменение профиля (логин, отображаемое имя, пароль) и смена роли (admin/user).
/// </summary>
[ApiController]
[Route("api/admin/users")]
[Authorize(Roles = "admin")]
public sealed class AdminUsersController : ControllerBase
{
    private readonly UserRepository _users;
    private readonly GroupService _groups;
    private readonly SessionService _sessions;
    private readonly PasswordHasher _hasher;
    private readonly TokenService _tokens;
    private readonly ConnectionManager _connections;

    /// <summary>Сериализует изменения ролей, чтобы два администратора не сняли роль друг с друга одновременно.</summary>
    private static readonly SemaphoreSlim UpdateGate = new(1, 1);

    public AdminUsersController(UserRepository users, GroupService groups, SessionService sessions,
        PasswordHasher hasher, TokenService tokens, ConnectionManager connections)
    {
        _users = users;
        _groups = groups;
        _sessions = sessions;
        _hasher = hasher;
        _tokens = tokens;
        _connections = connections;
    }

    /// <summary>Создать пользователя. Новый пользователь вступает в системную группу.</summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] AdminCreateUserRequest request, CancellationToken ct)
    {
        var username = (request.Username ?? "").Trim();
        var password = request.Password ?? "";
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? username : request.DisplayName.Trim();
        var role = NormalizeRole(request.Role);

        if (!AuthService.UsernameRegex().IsMatch(username))
            return ApiResults.BadRequest(ErrorKeys.UsernameInvalid);
        if (password.Length < 6)
            return ApiResults.BadRequest(ErrorKeys.PasswordTooShort);
        if (displayName.Length > 64)
            displayName = displayName[..64];
        if (await _users.GetByUsernameAsync(username, ct) is not null)
            return ApiResults.Conflict(ErrorKeys.UsernameTaken);

        var hash = _hasher.Hash(password);
        long userId;
        try
        {
            userId = await _users.CreateAsync(username, displayName, hash, role, TimeUtil.NowIso(), ct);
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            // Гонка двух одновременных регистраций с одинаковым логином.
            return ApiResults.Conflict(ErrorKeys.UsernameTaken);
        }

        // Авто-вступление в системную группу "general" (как при самостоятельной регистрации).
        await _groups.AddUserToSystemGroupAsync(userId, ct);

        var user = await _users.GetByIdAsync(userId, ct);
        var presence = await _sessions.GetPresenceAsync(userId, ct);
        var activeSessions = await _sessions.GetActiveSessionCountAsync(userId, ct);
        return Ok(DtoMapper.ToDto(user!, presence, activeSessions,
            _hasher.Verify(DefaultAdminCredentials.Password, user!.PasswordHash)));
    }

    /// <summary>Изменить данные пользователя: логин, отображаемое имя, пароль, роль.</summary>
    [HttpPut("{id:long}")]
    public async Task<IActionResult> Update(long id, [FromBody] AdminUpdateUserRequest request, CancellationToken ct)
    {
        await UpdateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await UpdateCoreAsync(id, request, ct).ConfigureAwait(false);
        }
        finally
        {
            UpdateGate.Release();
        }
    }

    private async Task<IActionResult> UpdateCoreAsync(long id, AdminUpdateUserRequest request, CancellationToken ct)
    {
        var existing = await _users.GetByIdAsync(id, ct);
        if (existing is null) return ApiResults.NotFound(ErrorKeys.UserNotFound);

        string? username = null;
        if (!string.IsNullOrWhiteSpace(request.Username))
        {
            username = request.Username.Trim();
            if (!AuthService.UsernameRegex().IsMatch(username))
                return ApiResults.BadRequest(ErrorKeys.UsernameInvalid);
            var taken = await _users.GetByUsernameAsync(username, ct);
            if (taken is not null && taken.Id != id)
                return ApiResults.Conflict(ErrorKeys.UsernameTaken);
        }

        string? displayName = null;
        if (!string.IsNullOrWhiteSpace(request.DisplayName))
        {
            displayName = request.DisplayName.Trim();
            if (displayName.Length > 64) displayName = displayName[..64];
        }

        string? passwordHash = null;
        if (!string.IsNullOrEmpty(request.Password))
        {
            if (request.Password.Length < 6)
                return ApiResults.BadRequest(ErrorKeys.PasswordTooShort);
            passwordHash = _hasher.Hash(request.Password);
        }

        string? role = null;
        if (!string.IsNullOrWhiteSpace(request.Role))
        {
            var normalized = NormalizeRole(request.Role);
            // Администратор не может снять роль сам с себя — сервер не должен остаться без админов.
            if (normalized != "admin" && string.Equals(existing.Role, "admin", StringComparison.OrdinalIgnoreCase))
            {
                var adminCount = (await _users.ListAsync(ct)).Count(u =>
                    string.Equals(u.Role, "admin", StringComparison.OrdinalIgnoreCase));
                if (adminCount <= 1)
                    return ApiResults.Forbidden(ErrorKeys.Forbidden);
            }
            role = normalized;
        }

        await _users.UpdateAsync(id, username, displayName, role, passwordHash, ct);

        // Смена пароля администратором должна завершать все сессии пользователя:
        // старые токены и уже открытые WebSocket-соединения больше не действительны.
        if (passwordHash is not null)
        {
            await _tokens.RevokeAllForUserAsync(id, ct).ConfigureAwait(false);
            await _sessions.TerminateAllForUserAsync(id, ct: ct).ConfigureAwait(false);
        }

        var user = await _users.GetByIdAsync(id, ct);
        var presence = await _sessions.GetPresenceAsync(user!.Id, ct);
        var activeSessions = await _sessions.GetActiveSessionCountAsync(user.Id, ct);
        return Ok(DtoMapper.ToDto(user, presence, activeSessions,
            _hasher.Verify(DefaultAdminCredentials.Password, user.PasswordHash)));
    }

    /// <summary>
    /// Удалить пользователя. Удалять нельзя только самого первого пользователя-администратора;
    /// остальные учётные записи (включая других администраторов) удаляются. Сообщения остаются
    /// в истории без автора, членства/токены/сессии удаляются каскадно.
    /// </summary>
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await UpdateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await DeleteCoreAsync(id, ct).ConfigureAwait(false);
        }
        finally
        {
            UpdateGate.Release();
        }
    }

    private async Task<IActionResult> DeleteCoreAsync(long id, CancellationToken ct)
    {
        var existing = await _users.GetByIdAsync(id, ct);
        if (existing is null) return ApiResults.NotFound(ErrorKeys.UserNotFound);
        if (await _users.IsFirstUserAsync(id, ct)) return ApiResults.Forbidden(ErrorKeys.CannotDeleteFirstAdmin);

        await _tokens.RevokeAllForUserAsync(id, ct).ConfigureAwait(false);
        await _sessions.TerminateAllForUserAsync(id, ct: ct).ConfigureAwait(false);
        await _users.DeleteAsync(id, ct).ConfigureAwait(false);
        await _connections.BroadcastAsync(JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.UserDeleted,
            userId = id
        })).ConfigureAwait(false);

        return NoContent();
    }

    /// <summary>Нормализация роли: известны только "admin" и "user"; пусто → "user".</summary>
    private static string NormalizeRole(string? role) =>
        string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase) ? "admin" : "user";
}
