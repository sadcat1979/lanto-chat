using LantoChat.Server.Api;
using LantoChat.Server.Services;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Controllers;

/// <summary>Экспорт и импорт данных сервера (ZIP с database.json, manifest.json и файлами вложений).</summary>
[ApiController]
[Route("api/admin")]
[Authorize(Roles = "admin")]
public sealed class AdminBackupController : ControllerBase
{
    /// <summary>Максимальный размер импортируемого архива, байт.</summary>
    private const long MaxImportBytes = 8L * 1024 * 1024 * 1024;

    private readonly BackupService _backup;

    public AdminBackupController(BackupService backup) => _backup = backup;

    /// <summary>Скачать ZIP-архив со всеми данными сервера.</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        var path = await _backup.CreateExportFileAsync(ct);
        // DeleteOnClose: временный архив удалится автоматически после того, как ASP.NET допишет его клиенту.
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            64 * 1024, FileOptions.DeleteOnClose | FileOptions.Asynchronous | FileOptions.SequentialScan);
        return File(stream, "application/zip", $"lantochat-export-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
    }

    /// <summary>Импортировать ZIP-архив: данные и файлы вложений полностью заменяются.</summary>
    [HttpPost("import")]
    [RequestSizeLimit(MaxImportBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxImportBytes)]
    public async Task<IActionResult> Import([FromForm] IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return ApiResults.BadRequest(ErrorKeys.ValidationFailed);

        await using var stream = file.OpenReadStream();
        var (result, error) = await _backup.ImportAsync(stream, ct);
        return error is null ? Ok(result) : ApiResults.BadRequest(error);
    }
}
