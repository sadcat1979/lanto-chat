using LantoChat.Server.Services;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Controllers;

/// <summary>Администрирование серверной автоочистки: состояние, срок хранения и ручной запуск.</summary>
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

    /// <summary>
    /// Изменить срок хранения (дней). 0 — данные не удаляются (автоочистка ничего не трогает).
    /// Значение сохраняется в server_settings и имеет приоритет над config.yaml.
    /// </summary>
    [HttpPut("config")]
    public async Task<IActionResult> UpdateConfig([FromBody] ServerCleanupRetentionRequest request, CancellationToken ct)
    {
        await _cleanup.SetRetentionDaysAsync(request.RetentionDays, ct);
        return Ok(await _cleanup.GetStatusAsync(ct));
    }

    /// <summary>Выполнить серверную очистку немедленно.</summary>
    [HttpPost("run")]
    public async Task<IActionResult> Run(CancellationToken ct)
    {
        return Ok(await _cleanup.RunAsync(ct));
    }
}
