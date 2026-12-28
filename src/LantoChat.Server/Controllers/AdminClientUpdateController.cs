using LantoChat.Server.Api;
using LantoChat.Server.Services;
using LantoChat.Shared;
using LantoChat.Server.WebSockets;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Controllers;

/// <summary>Публикация обновлений клиента администратором (админ-панель).</summary>
[ApiController]
[Route("api/admin/client")]
[Authorize(Roles = "admin")]
public sealed class AdminClientUpdateController : ControllerBase
{
    private const long MaxUpdateFileBytes = 512L * 1024 * 1024;

    private readonly ClientUpdateService _updates;
    private readonly ConnectionManager _connections;

    public AdminClientUpdateController(ClientUpdateService updates, ConnectionManager connections)
    {
        _updates = updates;
        _connections = connections;
    }

    /// <summary>
    /// Опубликовать обновление (multipart/form-data): file — exe, version, minVersion, changelogRu, changelogEn.
    /// </summary>
    [HttpPost("publish")]
    [RequestSizeLimit(MaxUpdateFileBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUpdateFileBytes)]
    public async Task<IActionResult> Publish(
        [FromForm] IFormFile? file,
        [FromForm] string? version,
        [FromForm] string? minVersion,
        [FromForm] string? changelogRu,
        [FromForm] string? changelogEn,
        CancellationToken ct)
    {
        if (file is null || file.Length == 0) return ApiResults.BadRequest(ErrorKeys.ValidationFailed);

        await using var stream = file.OpenReadStream();
        var (manifest, error) = await _updates.PublishAsync(stream, version, minVersion, changelogRu, changelogEn, ct);
        if (error is not null) return ApiResults.BadRequest(error);
        if (manifest is null) return ApiResults.BadRequest(ErrorKeys.UpdateNotFound);

        // Подключённые клиенты сразу узнают о публикации и начинают скачивание,
        // не дожидаясь перезапуска или ручной проверки из трея.
        await _connections.BroadcastAsync(JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.ClientUpdateAvailable,
            version = manifest.Version,
            minVersion = manifest.MinVersion,
            sha256 = manifest.Sha256,
            size = manifest.Size
        })).ConfigureAwait(false);
        return Ok(manifest);
    }
}
