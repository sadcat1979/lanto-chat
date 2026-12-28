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
    private readonly GeneralNotificationSettings _notifications;

    public AdminSettingsController(AuthService auth, GeneralNotificationSettings notifications)
    {
        _auth = auth;
        _notifications = notifications;
    }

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

    /// <summary>Состояние системных оповещений в общем чате.</summary>
    [HttpGet("general-notifications")]
    public async Task<IActionResult> GetGeneralNotifications(CancellationToken ct)
    {
        return Ok(new GeneralNotificationsStatusResponse { Enabled = await _notifications.IsEnabledAsync(ct) });
    }

    /// <summary>Включить/выключить системные оповещения в общем чате.</summary>
    [HttpPut("general-notifications")]
    public async Task<IActionResult> SetGeneralNotifications([FromBody] GeneralNotificationsSettingRequest request, CancellationToken ct)
    {
        await _notifications.SetEnabledAsync(request.Enabled, ct);
        return Ok(new GeneralNotificationsStatusResponse { Enabled = request.Enabled });
    }
}
