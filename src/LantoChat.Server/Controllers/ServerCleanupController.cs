using LantoChat.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Controllers;

/// <summary>Администрирование серверной автоочистки: состояние и ручной запуск.</summary>
[ApiController]
[Route("api/admin/cleanup/server")]
[Authorize(Roles = "admin")]
public sealed class ServerCleanupController : ControllerBase
{
    private readonly ServerCleanupService _cleanup;

    public ServerCleanupController(ServerCleanupService cleanup) => _cleanup = cleanup;

    /// <summary>Расписание, последний запуск и сколько сообщений/вложений будет удалено при следующем.</summary>
    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        return Ok(await _cleanup.GetStatusAsync(ct));
    }

    /// <summary>Выполнить серверную очистку немедленно.</summary>
    [HttpPost("run")]
    public async Task<IActionResult> Run(CancellationToken ct)
    {
        return Ok(await _cleanup.RunAsync(ct));
    }
}
