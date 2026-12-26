using System.IO;
using System.IO.Compression;
using LantoChat.Shared;

namespace LantoChat.Client.Services;

/// <summary>
/// Отправка и получение вложений: файл делится на чанки по Protocol.FileChunkSize (512 КБ),
/// каждый чанк отправляется отдельным запросом с повтором при обрыве (докачка),
/// папки упаковываются в zip во временной папке клиента, скачивание — с Range-докачкой
/// в %USERPROFILE%\Downloads\LantoChat с проверкой SHA-256.
/// </summary>
public sealed class AttachmentService
{
    private const int ChunkAttempts = 3;
    private readonly ApiClient _api;

    public AttachmentService(ApiClient api) => _api = api;

    /// <summary>
    /// Отправить файл или папку в чат. Возвращает созданное сообщение с вложением.
    /// progress получает (отправлено байт, всего байт).
    /// </summary>
    public Task<MessageDto> UploadAsync(long groupId, string path, string? text, string clientMessageId,
        Action<long, long>? progress = null, CancellationToken ct = default)
    {
        if (Directory.Exists(path))
            return UploadFolderAsync(groupId, path, text, clientMessageId, progress, ct);

        var fileName = Path.GetFileName(path);
        if (string.IsNullOrEmpty(fileName)) throw new ApiException(ErrorKeys.ValidationFailed, 0);
        return UploadFileCoreAsync(groupId, path, fileName, isDirectory: false, text, clientMessageId, progress, ct);
    }

    /// <summary>Упаковать папку в zip и отправить как вложение с признаком «папка».</summary>
    private async Task<MessageDto> UploadFolderAsync(long groupId, string folderPath, string? text, string clientMessageId,
        Action<long, long>? progress, CancellationToken ct)
    {
        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(folderPath));
        if (string.IsNullOrEmpty(folderName)) throw new ApiException(ErrorKeys.ValidationFailed, 0);

        ClientPaths.Ensure(ClientPaths.Temp);
        var zipPath = Path.Combine(ClientPaths.Temp, $"zip-{Guid.NewGuid():N}.zip");
        try
        {
            await Task.Run(() => ZipFile.CreateFromDirectory(folderPath, zipPath, CompressionLevel.Fastest, includeBaseDirectory: true), ct)
                .ConfigureAwait(false);
            return await UploadFileCoreAsync(groupId, zipPath, folderName + ".zip", isDirectory: true, text, clientMessageId, progress, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            try { File.Delete(zipPath); } catch { /* временный архив удалится при очистке */ }
        }
    }

    /// <summary>Загрузка файла чанками: старт → чанки (с докачкой) → завершение с проверкой SHA-256.</summary>
    private async Task<MessageDto> UploadFileCoreAsync(long groupId, string filePath, string fileName, bool isDirectory,
        string? text, string clientMessageId, Action<long, long>? progress, CancellationToken ct)
    {
        var size = new FileInfo(filePath).Length;
        var sha = await ApiClient.ComputeSha256Async(filePath, ct).ConfigureAwait(false);

        var start = await _api.StartUploadAsync(new UploadStartRequest
        {
            GroupId = groupId,
            FileName = fileName,
            Size = size,
            Sha256 = sha,
            IsDirectory = isDirectory,
            Text = string.IsNullOrWhiteSpace(text) ? null : text.Trim(),
            ClientMessageId = clientMessageId
        }, ct).ConfigureAwait(false);

        var chunkSize = start.ChunkSize > 0 ? start.ChunkSize : Protocol.FileChunkSize;
        var done = new HashSet<int>(start.ReceivedChunks);
        var sent = start.ReceivedBytes;
        progress?.Invoke(Math.Min(sent, size), size);

        var chunkCount = (int)((size + chunkSize - 1) / chunkSize);
        var buffer = new byte[chunkSize];

        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        for (var index = 0; index < chunkCount; index++)
        {
            ct.ThrowIfCancellationRequested();
            if (done.Contains(index)) continue;

            var offset = (long)index * chunkSize;
            var expected = (int)Math.Min(chunkSize, size - offset);
            fs.Seek(offset, SeekOrigin.Begin);

            var read = 0;
            while (read < expected)
            {
                var n = await fs.ReadAsync(buffer.AsMemory(read, expected - read), ct).ConfigureAwait(false);
                if (n == 0) break;
                read += n;
            }
            if (read != expected) throw new ApiException(ErrorKeys.UploadIncomplete, 0);

            var chunk = read == buffer.Length ? buffer : buffer[..read];
            await UploadChunkWithRetryAsync(start.UploadId, index, chunk, ct).ConfigureAwait(false);

            sent += expected;
            progress?.Invoke(Math.Min(sent, size), size);
        }

        return await _api.CompleteUploadAsync(start.UploadId, ct).ConfigureAwait(false);
    }

    /// <summary>Отправить чанк с повторами при сетевом обрыве (повтор идемпотентен: сервер пишет чанк по смещению).</summary>
    private async Task UploadChunkWithRetryAsync(string uploadId, int index, byte[] chunk, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _api.UploadChunkAsync(uploadId, index, chunk, ct).ConfigureAwait(false);
                return;
            }
            catch (ApiException ex) when (attempt < ChunkAttempts && ex.StatusCode == 0)
            {
                // Сетевая ошибка/таймаут — пауза и повтор.
                await Task.Delay(300 * attempt, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Скачать вложение в %USERPROFILE%\Downloads\LantoChat с докачкой (Range) и проверкой SHA-256.
    /// Возвращает полный путь сохранённого файла.
    /// </summary>
    public async Task<string> DownloadAsync(AttachmentDto attachment, Action<long, long>? progress = null, CancellationToken ct = default)
    {
        ClientPaths.Ensure(ClientPaths.Downloads);
        var target = MakeUniquePath(Path.Combine(ClientPaths.Downloads, SanitizeFileName(attachment.FileName)));
        var part = target + ".part";

        await _api.DownloadAttachmentAsync(attachment.Id, part, attachment.Size, attachment.Sha256, progress, ct).ConfigureAwait(false);
        File.Move(part, target, overwrite: true);
        return target;
    }

    /// <summary>Убрать из имени файла недопустимые символы и разделители пути.</summary>
    private static string SanitizeFileName(string? name)
    {
        var text = (name ?? "").Trim();
        text = Path.GetFileName(text);
        foreach (var c in Path.GetInvalidFileNameChars()) text = text.Replace(c, '_');
        if (text.Length == 0 || text is "." or "..") text = "file";
        return text;
    }

    /// <summary>Подобрать свободное имя: «file.txt», «file (1).txt», «file (2).txt»…</summary>
    private static string MakeUniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; i < 10_000; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{name} ({Guid.NewGuid():N}){ext}");
    }
}
