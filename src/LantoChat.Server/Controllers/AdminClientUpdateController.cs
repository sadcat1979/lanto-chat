using LantoChat.Server.Api;
using LantoChat.Server.Services;
using LantoChat.Shared;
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

    public AdminClientUpdateController(ClientUpdateService updates) => _updates = updates;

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
        return Ok(manifest);
    }
}
