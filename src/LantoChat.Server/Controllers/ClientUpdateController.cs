using LantoChat.Server.Api;
using LantoChat.Server.Services;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace LantoChat.Server.Controllers;

/// <summary>Публичные эндпоинты обновлений клиента: версия, проверка, скачивание.</summary>
[ApiController]
[Route("api/client")]
[AllowAnonymous]
public sealed class ClientUpdateController : ControllerBase
{
    private readonly ClientUpdateService _updates;

    public ClientUpdateController(ClientUpdateService updates) => _updates = updates;

    /// <summary>Манифест последнего опубликованного обновления.</summary>
    [HttpGet("version")]
    public IActionResult Version()
    {
        var manifest = _updates.GetManifest();
        return manifest is null ? ApiResults.NotFound(ErrorKeys.UpdateNotFound) : Ok(manifest);
    }

    /// <summary>
    /// Проверить обновление: ?current_version=1.0.0&amp;locale=ru&amp;protocol_version=1.
    /// 426 Upgrade Required — версия протокола клиента ниже требуемой.
    /// </summary>
    [HttpGet("check")]
    public IActionResult Check(
        [FromQuery(Name = "current_version")] string? currentVersion,
        [FromQuery(Name = "locale")] string? locale,
        [FromQuery(Name = "protocol_version")] int? protocolVersion)
    {
        var (response, upgradeRequired) = _updates.Check(currentVersion, locale, protocolVersion);
        if (upgradeRequired)
        {
            Response.StatusCode = StatusCodes.Status426UpgradeRequired;
            return new JsonResult(new ApiErrorResponse { Error = ErrorKeys.ClientVersionUnsupported });
        }
        return Ok(response);
    }

    /// <summary>Скачать файл обновления. Поддерживает Range (206) и ETag для докачки.</summary>
    [HttpGet("download")]
    public IActionResult Download()
    {
        var (fullPath, manifest) = _updates.GetDownloadFile();
        if (fullPath is null || manifest is null) return ApiResults.NotFound(ErrorKeys.UpdateNotFound);

        var etag = new EntityTagHeaderValue($"\"{manifest.Sha256}\"");
        return PhysicalFile(fullPath, "application/octet-stream", manifest.Filename,
            enableRangeProcessing: true, lastModified: null, entityTag: etag);
    }
}
