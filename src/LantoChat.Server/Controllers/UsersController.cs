using LantoChat.Server.Api;
using LantoChat.Server.Models;
using LantoChat.Server.Services;
using LantoChat.Server.Storage;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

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

    public UsersController(UserRepository users, SessionService sessions, ClientCleanupSection clientCleanup)
    {
        _users = users;
        _sessions = sessions;
        _clientCleanup = clientCleanup;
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
        return Ok(DtoMapper.ToDto(user, presence, activeSessions));
    }

    /// <summary>Профиль текущего пользователя: данные, все активные сессии, последняя очистка и срок хранения.</summary>
    [HttpGet("me/profile")]
    public async Task<IActionResult> MyProfile(CancellationToken ct)
    {
        var user = await _users.GetByIdAsync(User.GetUserId(), ct);
        if (user is null) return ApiResults.Unauthorized(ErrorKeys.Unauthorized);
        return Ok(await BuildProfileAsync(user, includeSessions: true, ct));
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
        return Ok(DtoMapper.ToDto(user, presence, activeSessions));
    }

    /// <summary>Собрать профиль: пользователь + presence + сессии + сведения о клиентской очистке.</summary>
    private async Task<UserProfileDto> BuildProfileAsync(UserRow user, bool includeSessions, CancellationToken ct)
    {
        var presence = await _sessions.GetPresenceAsync(user.Id, ct);
        var activeSessions = await _sessions.GetActiveSessionCountAsync(user.Id, ct);

        var profile = new UserProfileDto
        {
            User = DtoMapper.ToDto(user, presence, activeSessions),
            CleanupRetentionDays = _clientCleanup.RetentionDays,
            LastCleanupAt = await _sessions.GetLastCleanupAtAsync(user.Id, ct)
        };

        if (includeSessions)
            profile.Sessions = await _sessions.GetSessionsAsync(user.Id, includeInactive: false, ct);

        return profile;
    }
}
