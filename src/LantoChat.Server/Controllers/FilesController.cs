using LantoChat.Server.Api;
using LantoChat.Server.Services;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace LantoChat.Server.Controllers;

/// <summary>
/// Файловые вложения: чанкованная загрузка с докачкой (POST/PUT/GET /api/files/uploads...),
/// завершение загрузки с проверкой SHA-256 и скачивание с поддержкой Range (GET /api/files/{id}).
/// </summary>
[ApiController]
[Route("api/files")]
[Authorize]
public sealed class FilesController : ControllerBase
{
    private readonly FileStorageService _files;

    public FilesController(FileStorageService files) => _files = files;

    /// <summary>Начать загрузку файла в группу. Возвращает uploadId и размер чанка.</summary>
    [HttpPost("uploads")]
    public async Task<IActionResult> StartUpload([FromBody] UploadStartRequest request, CancellationToken ct)
    {
        var (response, error) = await _files.StartAsync(User.GetUserId(), request, ct);
        return error is null ? Ok(response) : MapError(error);
    }

    /// <summary>Загрузить чанк файла (тело запроса — байты чанка, не более chunkSize).</summary>
    [HttpPut("uploads/{uploadId}/chunks/{index:int}")]
    public async Task<IActionResult> UploadChunk(string uploadId, int index, CancellationToken ct)
    {
        var (response, error) = await _files.WriteChunkAsync(User.GetUserId(), uploadId, index, Request.Body, ct);
        return error is null ? Ok(response) : MapError(error);
    }

    /// <summary>Статус загрузки: какие чанки уже приняты (для докачки после обрыва).</summary>
    [HttpGet("uploads/{uploadId}")]
    public async Task<IActionResult> GetUploadStatus(string uploadId, CancellationToken ct)
    {
        var (response, error) = await _files.GetStatusAsync(User.GetUserId(), uploadId, ct);
        return error is null ? Ok(response) : MapError(error);
    }

    /// <summary>Завершить загрузку: проверка SHA-256, создание сообщения с вложением и рассылка message_new.</summary>
    [HttpPost("uploads/{uploadId}/complete")]
    public async Task<IActionResult> CompleteUpload(string uploadId, CancellationToken ct)
    {
        var (message, error) = await _files.CompleteAsync(User.GetUserId(), uploadId, ct);
        return error is null ? Ok(message) : MapError(error);
    }

    /// <summary>
    /// Скачать вложение. Поддерживает Range (206 Partial Content) и ETag для докачки:
    /// клиент отправляет Range: bytes=N- и If-Range: "{sha256}".
    /// </summary>
    [HttpGet("{id:long}")]
    public async Task<IActionResult> Download(long id, CancellationToken ct)
    {
        var (attachment, fullPath, error) = await _files.GetForDownloadAsync(User.GetUserId(), User.IsAdmin(), id, ct);
        if (error is not null) return MapError(error);

        var etag = new EntityTagHeaderValue($"\"{attachment!.Sha256}\"");
        return PhysicalFile(fullPath!, "application/octet-stream", attachment.FileName,
            enableRangeProcessing: true, lastModified: null, entityTag: etag);
    }

    /// <summary>Сопоставление ключа ошибки с HTTP-статусом.</summary>
    private IActionResult MapError(string error) => error switch
    {
        ErrorKeys.UploadNotFound => ApiResults.NotFound(error),
        ErrorKeys.AttachmentNotFound => ApiResults.NotFound(error),
        ErrorKeys.GroupNotFound => ApiResults.NotFound(error),
        ErrorKeys.NotGroupMember => ApiResults.Forbidden(error),
        ErrorKeys.FileTooLarge => ApiResults.Error(error, StatusCodes.Status413PayloadTooLarge),
        _ => ApiResults.BadRequest(error)
    };
}
