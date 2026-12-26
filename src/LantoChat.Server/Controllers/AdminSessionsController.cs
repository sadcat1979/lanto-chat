using LantoChat.Server.Api;
using LantoChat.Server.Services;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Controllers;

/// <summary>Административное управление сессиями: список всех сессий и принудительное завершение.</summary>
[ApiController]
[Route("api/admin/sessions")]
[Authorize(Roles = "admin")]
public sealed class AdminSessionsController : ControllerBase
{
    private readonly SessionService _sessions;

    public AdminSessionsController(SessionService sessions) => _sessions = sessions;

    /// <summary>Список сессий. includeInactive=true — включая завершённые; userId — фильтр по пользователю.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool includeInactive = false, [FromQuery] long? userId = null, CancellationToken ct = default)
    {
        var list = await _sessions.GetAllSessionsAsync(userId, includeInactive, ct);
        return Ok(list);
    }

    /// <summary>Завершить сессию: клиент получает session_terminated, соединение закрывается.</summary>
    [HttpPost("{id}/terminate")]
    public async Task<IActionResult> Terminate(string id, CancellationToken ct)
    {
        var (ok, error) = await _sessions.TerminateAsync(id, ct);
        if (!ok)
        {
            return error == ErrorKeys.SessionNotFound
                ? ApiResults.NotFound(ErrorKeys.SessionNotFound)
                : ApiResults.Error(error!, StatusCodes.Status400BadRequest);
        }
        return Ok(new { sessionId = id, terminated = true });
    }
}
