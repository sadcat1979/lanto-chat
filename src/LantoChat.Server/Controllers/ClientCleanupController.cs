using LantoChat.Server.Api;
using LantoChat.Server.Services;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Controllers;

/// <summary>Администрирование очистки клиентских профилей (вкладка «Клиентские профили»).</summary>
[ApiController]
[Route("api/admin/cleanup/client")]
[Authorize(Roles = "admin")]
public sealed class ClientCleanupController : ControllerBase
{
    private readonly ClientCleanupDispatchService _cleanup;

    public ClientCleanupController(ClientCleanupDispatchService cleanup) => _cleanup = cleanup;

    /// <summary>Текущая конфигурация клиентской очистки.</summary>
    [HttpGet("config")]
    public IActionResult GetConfig() => Ok(_cleanup.GetConfig());

    /// <summary>Изменить конфигурацию: сохраняется в config.yaml и рассылается клиентам (cleanup_config_update).</summary>
    [HttpPut("config")]
    public async Task<IActionResult> UpdateConfig([FromBody] ClientCleanupConfigDto request, CancellationToken ct)
    {
        var (config, error) = await _cleanup.UpdateConfigAsync(request, ct);
        return error is null ? Ok(config) : ApiResults.BadRequest(error);
    }

    /// <summary>Очистить сейчас во всех сессиях (cleanup_command всем активным сессиям).</summary>
    [HttpPost("run")]
    public async Task<IActionResult> RunAll(CancellationToken ct)
    {
        var (status, error) = await _cleanup.RunAllAsync(ct);
        if (error is not null) return MapError(error);
        return Ok(status);
    }

    /// <summary>Очистить сейчас у пользователя (cleanup_command всем его активным сессиям).</summary>
    [HttpPost("run/{userId:long}")]
    public async Task<IActionResult> RunForUser(long userId, CancellationToken ct)
    {
        var (status, error) = await _cleanup.RunForUserAsync(userId, ct);
        if (error is not null) return MapError(error);
        return Ok(status);
    }

    /// <summary>Отчёты клиентов о выполнении очистки (таблица по машинам).</summary>
    [HttpGet("reports")]
    public async Task<IActionResult> Reports([FromQuery] string? commandId = null, [FromQuery] int limit = 100, CancellationToken ct = default)
    {
        return Ok(await _cleanup.GetReportsAsync(commandId, limit, ct));
    }

    /// <summary>Сводка: конфиг, следующее расписание, последняя команда и кто из сессий отчитался.</summary>
    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        return Ok(await _cleanup.GetStatusAsync(ct));
    }

    private IActionResult MapError(string error) => error switch
    {
        ErrorKeys.NoActiveSessions => ApiResults.Error(error, StatusCodes.Status409Conflict),
        _ => ApiResults.BadRequest(error)
    };
}
