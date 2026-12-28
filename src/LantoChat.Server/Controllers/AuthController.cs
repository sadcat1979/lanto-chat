using LantoChat.Server.Api;
using LantoChat.Server.Services;
using LantoChat.Server.Storage;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Controllers;

/// <summary>Регистрация, вход, выход и информация о текущем пользователе.</summary>
[ApiController]
[Route("api/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly AuthService _auth;
    private readonly UserRepository _users;
    private readonly SessionService _sessions;

    public AuthController(AuthService auth, UserRepository users, SessionService sessions)
    {
        _auth = auth;
        _users = users;
        _sessions = sessions;
    }

    /// <summary>Регистрация. Первый зарегистрированный пользователь получает роль admin.</summary>
    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request, CancellationToken ct)
    {
        var (response, error) = await _auth.RegisterAsync(request, ct);
        if (error is not null)
        {
            var status = error switch
            {
                ErrorKeys.UsernameTaken => StatusCodes.Status409Conflict,
                ErrorKeys.RegistrationDisabled => StatusCodes.Status403Forbidden,
                _ => StatusCodes.Status400BadRequest
            };
            return ApiResults.Error(error, status);
        }
        return Ok(response);
    }

    /// <summary>Открыта ли самостоятельная регистрация (для формы входа).</summary>
    [HttpGet("registration-status")]
    [AllowAnonymous]
    public async Task<IActionResult> RegistrationStatus(CancellationToken ct)
    {
        return Ok(new RegistrationStatusResponse { Enabled = await _auth.IsRegistrationEnabledAsync(ct) });
    }

    /// <summary>Вход по логину и паролю. Возвращает токен.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken ct)
    {
        var (response, error) = await _auth.LoginAsync(request, ct);
        if (error is not null) return ApiResults.Unauthorized(error);
        return Ok(response);
    }

    /// <summary>Выход: токен отзывается.</summary>
    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        await _auth.LogoutAsync(Request.GetBearerToken(), ct);
        return NoContent();
    }

    /// <summary>Текущий пользователь по токену.</summary>
    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var user = await _users.GetByIdAsync(User.GetUserId(), ct);
        if (user is null) return ApiResults.Unauthorized(ErrorKeys.Unauthorized);
        var presence = await _sessions.GetPresenceAsync(user.Id, ct);
        var activeSessions = await _sessions.GetActiveSessionCountAsync(user.Id, ct);
        return Ok(DtoMapper.ToDto(user, presence, activeSessions, _auth.IsDefaultPassword(user)));
    }
}
