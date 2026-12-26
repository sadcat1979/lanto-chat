using LantoChat.Server.Api;
using LantoChat.Server.Services;
using LantoChat.Server.Storage;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Controllers;

/// <summary>Пользователи: список и данные текущего пользователя.</summary>
[ApiController]
[Route("api/users")]
[Authorize]
public sealed class UsersController : ControllerBase
{
    private readonly UserRepository _users;

    public UsersController(UserRepository users) => _users = users;

    /// <summary>Список всех пользователей.</summary>
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var rows = await _users.ListAsync(ct);
        return Ok(rows.Select(r => DtoMapper.ToDto(r)).ToList());
    }

    /// <summary>Текущий пользователь.</summary>
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var user = await _users.GetByIdAsync(User.GetUserId(), ct);
        if (user is null) return ApiResults.Unauthorized(ErrorKeys.Unauthorized);
        return Ok(DtoMapper.ToDto(user));
    }

    /// <summary>Пользователь по идентификатору.</summary>
    [HttpGet("{id:long}")]
    public async Task<IActionResult> GetById(long id, CancellationToken ct)
    {
        var user = await _users.GetByIdAsync(id, ct);
        if (user is null) return ApiResults.NotFound(ErrorKeys.UserNotFound);
        return Ok(DtoMapper.ToDto(user));
    }
}
