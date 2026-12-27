using LantoChat.Server.Services;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Controllers;

/// <summary>Административные настройки сервера (переключатели в админ-панели).</summary>
[ApiController]
[Route("api/admin/settings")]
[Authorize(Roles = "admin")]
public sealed class AdminSettingsController : ControllerBase
{
    private readonly AuthService _auth;

    public AdminSettingsController(AuthService auth) => _auth = auth;

    /// <summary>Состояние переключателя самостоятельной регистрации.</summary>
    [HttpGet("registration")]
    public async Task<IActionResult> GetRegistration(CancellationToken ct)
    {
        return Ok(new RegistrationStatusResponse { Enabled = await _auth.IsRegistrationEnabledAsync(ct) });
    }

    /// <summary>Включить/выключить самостоятельную регистрацию пользователей.</summary>
    [HttpPut("registration")]
    public async Task<IActionResult> SetRegistration([FromBody] RegistrationSettingRequest request, CancellationToken ct)
    {
        await _auth.SetRegistrationEnabledAsync(request.Enabled, ct);
        return Ok(new RegistrationStatusResponse { Enabled = request.Enabled });
    }
}
