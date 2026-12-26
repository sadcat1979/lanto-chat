using LantoChat.Server.Api;
using LantoChat.Server.Services;
using LantoChat.Server.Storage;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Controllers;

/// <summary>Пользователи: список и данные текущего пользователя (с presence и числом активных сессий).</summary>
[ApiController]
[Route("api/users")]
[Authorize]
public sealed class UsersController : ControllerBase
{
    private readonly UserRepository _users;
    private readonly SessionService _sessions;

    public UsersController(UserRepository users, SessionService sessions)
    {
        _users = users;
        _sessions = sessions;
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
}
