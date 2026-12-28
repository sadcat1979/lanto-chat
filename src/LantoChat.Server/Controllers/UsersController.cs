using LantoChat.Server.Api;
using LantoChat.Server.Models;
using LantoChat.Server.Security;
using LantoChat.Server.Services;
using LantoChat.Server.Storage;
using LantoChat.Server.WebSockets;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace LantoChat.Server.Controllers;

/// <summary>Пользователи: список, текущий пользователь, профили с сессиями и сведениями об очистке.</summary>
[ApiController]
[Route("api/users")]
[Authorize]
public sealed class UsersController : ControllerBase
{
    private readonly UserRepository _users;
    private readonly SessionService _sessions;
    private readonly ClientCleanupSection _clientCleanup;
    private readonly AuthService _auth;
    private readonly TokenService _tokens;
    private readonly ConnectionManager _connections;

    public UsersController(UserRepository users, SessionService sessions, ClientCleanupSection clientCleanup,
        AuthService auth, TokenService tokens, ConnectionManager connections)
    {
        _users = users;
        _sessions = sessions;
        _clientCleanup = clientCleanup;
        _auth = auth;
        _tokens = tokens;
        _connections = connections;
    }

    /// <summary>Список всех пользователей.</summary>
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var rows = await _users.ListAsync(ct);
        var result = new List<UserDto>(rows.Count);
        foreach (var row in rows)
        {
            var presence = await _sessions.GetPresenceAsync(row.Id, ct);
            var activeSessions = await _sessions.GetActiveSessionCountAsync(row.Id, ct);
            result.Add(DtoMapper.ToDto(row, presence, activeSessions));
        }
        return Ok(result);
    }

    /// <summary>Текущий пользователь.</summary>
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var user = await _users.GetByIdAsync(User.GetUserId(), ct);
        if (user is null) return ApiResults.Unauthorized(ErrorKeys.Unauthorized);
        var presence = await _sessions.GetPresenceAsync(user.Id, ct);
        var activeSessions = await _sessions.GetActiveSessionCountAsync(user.Id, ct);
        return Ok(DtoMapper.ToDto(user, presence, activeSessions, _auth.IsDefaultPassword(user)));
    }

    /// <summary>Профиль текущего пользователя: данные, все активные сессии, последняя очистка и срок хранения.</summary>
    [HttpGet("me/profile")]
    public async Task<IActionResult> MyProfile(CancellationToken ct)
    {
        var user = await _users.GetByIdAsync(User.GetUserId(), ct);
        if (user is null) return ApiResults.Unauthorized(ErrorKeys.Unauthorized);
        return Ok(await BuildProfileAsync(user, includeSessions: true, ct));
    }

    /// <summary>Переименовать себя: изменить свой логин и отображаемое имя.</summary>
    [HttpPut("me")]
    public async Task<IActionResult> UpdateMe([FromBody] UpdateProfileRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var existing = await _users.GetByIdAsync(userId, ct);
        if (existing is null) return ApiResults.Unauthorized(ErrorKeys.Unauthorized);

        var username = (request.Username ?? "").Trim();
        if (!AuthService.UsernameRegex().IsMatch(username))
            return ApiResults.BadRequest(ErrorKeys.UsernameInvalid);

        var taken = await _users.GetByUsernameAsync(username, ct);
        if (taken is not null && taken.Id != userId)
            return ApiResults.Conflict(ErrorKeys.UsernameTaken);

        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? username : request.DisplayName.Trim();
        if (displayName.Length > 64) displayName = displayName[..64];
        var mobilePhone = NormalizePhone(request.MobilePhone);
        var workPhone = NormalizePhone(request.WorkPhone);

        try
        {
            await _users.UpdateProfileAsync(userId, username, displayName, mobilePhone, workPhone, ct);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            return ApiResults.Conflict(ErrorKeys.UsernameTaken);
        }

        var user = await _users.GetByIdAsync(userId, ct);
        if (user is null) return ApiResults.Unauthorized(ErrorKeys.Unauthorized);
        var presence = await _sessions.GetPresenceAsync(user.Id, ct);
        var activeSessions = await _sessions.GetActiveSessionCountAsync(user.Id, ct);

        // Остальным сессиям сообщаем обновлённый профиль (без служебного флага пароля).
        await _connections.BroadcastAsync(JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.UserUpdated,
            user = DtoMapper.ToDto(user, presence, activeSessions)
        }));

        return Ok(DtoMapper.ToDto(user, presence, activeSessions, _auth.IsDefaultPassword(user)));
    }

    /// <summary>Выбрать крупный эмодзи-аватар (фото-аватар при этом удаляется).</summary>
    [HttpPut("me/avatar/emoji")]
    public async Task<IActionResult> SetAvatarEmoji([FromBody] AvatarEmojiRequest request, CancellationToken ct)
    {
        var emoji = (request.Emoji ?? "").Trim();
        if (emoji.Length == 0 || emoji.Length > 32) return ApiResults.BadRequest(ErrorKeys.ValidationFailed);

        var userId = User.GetUserId();
        await _users.SetAvatarEmojiAsync(userId, emoji, ct);
        return await OwnAvatarResultAsync(userId, ct);
    }

    /// <summary>Загрузить фото-аватар (уменьшенное клиентом изображение в base64).</summary>
    [HttpPut("me/avatar/photo")]
    public async Task<IActionResult> SetAvatarPhoto([FromBody] AvatarPhotoRequest request, CancellationToken ct)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(request.DataBase64 ?? ""); }
        catch (FormatException) { return ApiResults.BadRequest(ErrorKeys.ValidationFailed); }
        if (bytes.Length == 0 || bytes.Length > 2 * 1024 * 1024)
            return ApiResults.BadRequest(ErrorKeys.ValidationFailed);

        var contentType = (request.ContentType ?? "").Trim().ToLowerInvariant();
        if (contentType is not ("image/png" or "image/jpeg" or "image/webp"))
            return ApiResults.BadRequest(ErrorKeys.ValidationFailed);

        var userId = User.GetUserId();
        await _users.SetAvatarPhotoAsync(userId, contentType, bytes, TimeUtil.NowIso(), ct);
        return await OwnAvatarResultAsync(userId, ct);
    }

    /// <summary>Удалить аватар пользователя (и фото, и эмодзи).</summary>
    [HttpDelete("me/avatar")]
    public async Task<IActionResult> DeleteAvatar(CancellationToken ct)
    {
        var userId = User.GetUserId();
        await _users.DeleteAvatarAsync(userId, ct);
        return await OwnAvatarResultAsync(userId, ct);
    }

    /// <summary>Фото-аватар пользователя (доступен любому авторизованному клиенту).</summary>
    [HttpGet("{id:long}/avatar")]
    public async Task<IActionResult> GetAvatar(long id, CancellationToken ct)
    {
        var avatar = await _users.GetAvatarAsync(id, ct);
        if (avatar is null) return ApiResults.NotFound(ErrorKeys.AttachmentNotFound);
        return File(avatar.Data, avatar.ContentType);
    }

    /// <summary>
    /// Сменить собственный пароль. Остальные сессии и токены завершаются,
    /// текущая сессия (SessionId из запроса) остаётся активной.
    /// </summary>
    [HttpPut("me/password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var (user, error) = await _auth.ChangePasswordAsync(userId, request.CurrentPassword, request.NewPassword, ct);
        if (error is not null)
        {
            return error switch
            {
                ErrorKeys.UserNotFound or ErrorKeys.Unauthorized => ApiResults.Unauthorized(error),
                _ => ApiResults.BadRequest(error)
            };
        }

        await _tokens.RevokeAllExceptAsync(userId, Request.GetBearerToken(), ct);
        await _sessions.TerminateAllForUserAsync(userId, request.SessionId, ct);

        var presence = await _sessions.GetPresenceAsync(userId, ct);
        var activeSessions = await _sessions.GetActiveSessionCountAsync(userId, ct);
        return Ok(DtoMapper.ToDto(user!, presence, activeSessions, _auth.IsDefaultPassword(user!)));
    }

    /// <summary>Профиль пользователя по идентификатору. Сессии видны только администратору.</summary>
    [HttpGet("{id:long}/profile")]
    public async Task<IActionResult> Profile(long id, CancellationToken ct)
    {
        var user = await _users.GetByIdAsync(id, ct);
        if (user is null) return ApiResults.NotFound(ErrorKeys.UserNotFound);

        var includeSessions = User.IsAdmin() || User.GetUserId() == id;
        return Ok(await BuildProfileAsync(user, includeSessions, ct));
    }

    /// <summary>Пользователь по идентификатору.</summary>
    [HttpGet("{id:long}")]
    public async Task<IActionResult> GetById(long id, CancellationToken ct)
    {
        var user = await _users.GetByIdAsync(id, ct);
        if (user is null) return ApiResults.NotFound(ErrorKeys.UserNotFound);
        var presence = await _sessions.GetPresenceAsync(user.Id, ct);
        var activeSessions = await _sessions.GetActiveSessionCountAsync(user.Id, ct);
        return Ok(DtoMapper.ToDto(user, presence, activeSessions, _auth.IsDefaultPassword(user)));
    }

    /// <summary>Собрать профиль: пользователь + presence + сессии + сведения о клиентской очистке.</summary>
    private async Task<UserProfileDto> BuildProfileAsync(UserRow user, bool includeSessions, CancellationToken ct)
    {
        var presence = await _sessions.GetPresenceAsync(user.Id, ct);
        var activeSessions = await _sessions.GetActiveSessionCountAsync(user.Id, ct);

        var profile = new UserProfileDto
        {
            User = DtoMapper.ToDto(user, presence, activeSessions, _auth.IsDefaultPassword(user)),
            CleanupRetentionDays = _clientCleanup.RetentionDays,
            LastCleanupAt = await _sessions.GetLastCleanupAtAsync(user.Id, ct)
        };

        if (includeSessions)
            profile.Sessions = await _sessions.GetSessionsAsync(user.Id, includeInactive: false, ct);

        return profile;
    }

    private async Task<IActionResult> OwnAvatarResultAsync(long userId, CancellationToken ct)
    {
        var user = await _users.GetByIdAsync(userId, ct);
        if (user is null) return ApiResults.Unauthorized(ErrorKeys.Unauthorized);
        var presence = await _sessions.GetPresenceAsync(user.Id, ct);
        var activeSessions = await _sessions.GetActiveSessionCountAsync(user.Id, ct);
        await _connections.BroadcastAsync(JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.UserUpdated,
            user = DtoMapper.ToDto(user, presence, activeSessions)
        }));
        return Ok(DtoMapper.ToDto(user, presence, activeSessions, _auth.IsDefaultPassword(user)));
    }

    private static string? NormalizePhone(string? raw)
    {
        var value = (raw ?? "").Trim();
        if (value.Length == 0) return null;
        return value.Length > 64 ? value[..64] : value;
    }
}
