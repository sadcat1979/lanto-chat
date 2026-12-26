using System.Collections.Concurrent;
using System.Security.Cryptography;
using LantoChat.Server.Models;
using LantoChat.Server.Storage;
using LantoChat.Server.WebSockets;
using LantoChat.Shared;

namespace LantoChat.Server.Services;

/// <summary>
/// Файловое хранилище вложений: чанкованная загрузка (512 КБ на чанк) с докачкой,
/// проверка SHA-256 после сборки, дедупликация по хэшу и выдача файлов с поддержкой Range.
/// Файлы лежат в data/files/{sha256[..2]}/{sha256}; незавершённые загрузки — в data/files/uploads/{uploadId}.part.
/// </summary>
public sealed class FileStorageService
{
    private readonly FilesSection _files;
    private readonly ServerPaths _paths;
    private readonly AttachmentRepository _attachments;
    private readonly MessageRepository _messages;
    private readonly ReceiptService _receipts;
    private readonly GroupRepository _groups;
    private readonly UserRepository _users;
    private readonly ConnectionManager _connections;
    private readonly SessionSyncService _sync;
    private readonly ILogger<FileStorageService> _logger;

    private readonly string _filesRoot;
    private readonly string _uploadsRoot;

    /// <summary>Активные загрузки в памяти (живут до завершения или перезапуска сервера).</summary>
    private readonly ConcurrentDictionary<string, UploadState> _uploads = new(StringComparer.Ordinal);

    public FileStorageService(
        FilesSection files,
        ServerPaths paths,
        AttachmentRepository attachments,
        MessageRepository messages,
        ReceiptService receipts,
        GroupRepository groups,
        UserRepository users,
        ConnectionManager connections,
        SessionSyncService sync,
        ILogger<FileStorageService> logger)
    {
        _files = files;
        _paths = paths;
        _attachments = attachments;
        _messages = messages;
        _receipts = receipts;
        _groups = groups;
        _users = users;
        _connections = connections;
        _sync = sync;
        _logger = logger;

        _filesRoot = Path.GetFullPath(Path.IsPathRooted(files.StoragePath)
            ? files.StoragePath
            : Path.Combine(paths.RootDir, files.StoragePath));
        _uploadsRoot = Path.Combine(_filesRoot, "uploads");
    }

    /// <summary>Каталог незавершённых загрузок (для диагностики и очистки).</summary>
    public string UploadsRoot => _uploadsRoot;

    /// <summary>
    /// При старте сервера состояние незавершённых загрузок потеряно — удаляем оставшиеся .part,
    /// чтобы клиент начал загрузку заново.
    /// </summary>
    public void CleanupStaleUploads()
    {
        if (!Directory.Exists(_uploadsRoot)) return;
        foreach (var file in Directory.EnumerateFiles(_uploadsRoot, "*.part"))
        {
            try { File.Delete(file); }
            catch (Exception ex) { _logger.LogWarning(ex, "Не удалось удалить старый фрагмент загрузки {File}", file); }
        }
    }

    /// <summary>Начать загрузку: проверить параметры и членство в группе, создать .part и состояние.</summary>
    public async Task<(UploadStartResponse? Response, string? Error)> StartAsync(long userId, UploadStartRequest request, CancellationToken ct = default)
    {
        var fileName = SanitizeFileName(request.FileName);
        if (fileName is null) return (null, ErrorKeys.ValidationFailed);

        var maxBytes = Math.Max(1, _files.MaxUploadSizeMb) * 1024L * 1024L;
        if (request.Size < 0 || request.Size > maxBytes) return (null, ErrorKeys.FileTooLarge);

        var sha = (request.Sha256 ?? "").Trim().ToLowerInvariant();
        if (sha.Length != 64 || !sha.All(Uri.IsHexDigit)) return (null, ErrorKeys.ValidationFailed);

        var text = request.Text?.Trim();
        if (!string.IsNullOrEmpty(text) && text.Length > MessageService.MaxTextLength) return (null, ErrorKeys.ValidationFailed);

        if (await _groups.GetByIdAsync(request.GroupId, ct).ConfigureAwait(false) is null) return (null, ErrorKeys.GroupNotFound);
        if (!await _groups.IsMemberAsync(request.GroupId, userId, ct).ConfigureAwait(false)) return (null, ErrorKeys.NotGroupMember);

        DropExpiredUploads();

        var uploadId = Guid.NewGuid().ToString("N");
        var partPath = Path.Combine(_uploadsRoot, uploadId + ".part");
        Directory.CreateDirectory(_uploadsRoot);

        var state = new UploadState
        {
            Id = uploadId,
            UserId = userId,
            GroupId = request.GroupId,
            FileName = fileName,
            Size = request.Size,
            Sha256 = sha,
            IsDirectory = request.IsDirectory,
            Text = string.IsNullOrEmpty(text) ? null : text,
            ClientMessageId = request.ClientMessageId,
            ChunkSize = Protocol.FileChunkSize,
            PartPath = partPath,
            CreatedUtc = DateTime.UtcNow
        };

        await using (var fs = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, useAsync: true))
        {
            await fs.FlushAsync(ct).ConfigureAwait(false);
        }
        _uploads[uploadId] = state;

        return (new UploadStartResponse
        {
            UploadId = uploadId,
            ChunkSize = state.ChunkSize,
            ReceivedBytes = 0,
            ReceivedChunks = new List<int>()
        }, null);
    }

    /// <summary>Принять чанк файла и записать его по смещению index * chunkSize.</summary>
    public async Task<(UploadChunkResponse? Response, string? Error)> WriteChunkAsync(long userId, string uploadId, int index, Stream body, CancellationToken ct = default)
    {
        if (!_uploads.TryGetValue(uploadId, out var state) || state.UserId != userId)
            return (null, ErrorKeys.UploadNotFound);

        var chunkCount = ChunkCount(state);
        if (index < 0 || index >= chunkCount) return (null, ErrorKeys.ValidationFailed);

        var offset = (long)index * state.ChunkSize;
        var expected = (int)Math.Min(state.ChunkSize, state.Size - offset);

        // Тело чанка должно быть ровно ожидаемого размера.
        var buffer = new byte[expected];
        var total = 0;
        while (total < expected)
        {
            var read = await body.ReadAsync(buffer.AsMemory(total, expected - total), ct).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
        }
        var extra = new byte[1];
        var extraRead = await body.ReadAsync(extra, ct).ConfigureAwait(false);
        if (total != expected || extraRead > 0) return (null, ErrorKeys.ValidationFailed);

        long receivedBytes;
        await state.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var fs = new FileStream(state.PartPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 64 * 1024, useAsync: true);
            fs.Seek(offset, SeekOrigin.Begin);
            await fs.WriteAsync(buffer, 0, total, ct).ConfigureAwait(false);
            await fs.FlushAsync(ct).ConfigureAwait(false);
            state.Received.Add(index);
            receivedBytes = ComputeReceivedBytes(state);
        }
        finally
        {
            state.Gate.Release();
        }

        return (new UploadChunkResponse { UploadId = uploadId, Index = index, ReceivedBytes = receivedBytes }, null);
    }

    /// <summary>Статус загрузки: принятые чанки и непрерывный префикс байт (для докачки).</summary>
    public async Task<(UploadStatusResponse? Response, string? Error)> GetStatusAsync(long userId, string uploadId, CancellationToken ct = default)
    {
        if (!_uploads.TryGetValue(uploadId, out var state) || state.UserId != userId)
            return (null, ErrorKeys.UploadNotFound);

        await state.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return (new UploadStatusResponse
            {
                UploadId = state.Id,
                FileName = state.FileName,
                Size = state.Size,
                ChunkSize = state.ChunkSize,
                ReceivedBytes = ComputeReceivedBytes(state),
                ReceivedChunks = state.Received.OrderBy(i => i).ToList()
            }, null);
        }
        finally
        {
            state.Gate.Release();
        }
    }

    /// <summary>
    /// Завершить загрузку: проверить полноту и SHA-256, перенести файл в хранилище,
    /// создать вложение и сообщение kind=file, разослать message_new и unread_changed.
    /// </summary>
    public async Task<(MessageDto? Message, string? Error)> CompleteAsync(long userId, string uploadId, CancellationToken ct = default)
    {
        if (!_uploads.TryGetValue(uploadId, out var state) || state.UserId != userId)
            return (null, ErrorKeys.UploadNotFound);

        long messageId;
        long attachmentId;
        List<long> memberIds;
        MessageDto? dto;

        await state.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (state.Received.Count < ChunkCount(state)) return (null, ErrorKeys.UploadIncomplete);

            // Проверка целостности: SHA-256 всего файла должен совпасть с заявленным.
            string actualHash;
            await using (var fs = new FileStream(state.PartPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true))
            {
                actualHash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
            }
            if (!actualHash.Equals(state.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(state.PartPath);
                _uploads.TryRemove(uploadId, out _);
                _logger.LogWarning("Загрузка {UploadId} ({FileName}): SHA-256 не совпал (ожидался {Expected}, получен {Actual})",
                    uploadId, state.FileName, state.Sha256, actualHash);
                return (null, ErrorKeys.FileIntegrityFailed);
            }

            // Участника могли исключить из группы во время загрузки — проверяем повторно.
            if (await _groups.GetByIdAsync(state.GroupId, ct).ConfigureAwait(false) is null)
            {
                TryDelete(state.PartPath);
                _uploads.TryRemove(uploadId, out _);
                return (null, ErrorKeys.GroupNotFound);
            }
            if (!await _groups.IsMemberAsync(state.GroupId, userId, ct).ConfigureAwait(false))
            {
                TryDelete(state.PartPath);
                _uploads.TryRemove(uploadId, out _);
                return (null, ErrorKeys.NotGroupMember);
            }

            // Хранилище: data/files/{первые 2 символа хэша}/{sha256} (дедупликация по содержимому).
            var storedPath = $"{actualHash[..2]}/{actualHash}";
            var fullPath = Path.Combine(_filesRoot, actualHash[..2], actualHash);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            if (File.Exists(fullPath)) TryDelete(state.PartPath);
            else File.Move(state.PartPath, fullPath);

            var now = TimeUtil.NowIso();
            attachmentId = await _attachments.InsertAsync(new AttachmentRow
            {
                GroupId = state.GroupId,
                UploadedBy = userId,
                FileName = state.FileName,
                Size = state.Size,
                Sha256 = actualHash,
                StoredPath = storedPath,
                IsDirectory = state.IsDirectory,
                CreatedAt = now
            }, ct).ConfigureAwait(false);

            messageId = await _messages.InsertAsync(new MessageRow
            {
                GroupId = state.GroupId,
                UserId = userId,
                Kind = "file",
                Text = state.Text,
                AttachmentId = attachmentId,
                CreatedAt = now
            }, ct).ConfigureAwait(false);

            memberIds = await _groups.GetMemberIdsAsync(state.GroupId, ct).ConfigureAwait(false);
            await _receipts.CreateForMessageAsync(messageId, userId, memberIds, ct).ConfigureAwait(false);

            dto = await BuildMessageDtoAsync(messageId, userId, state.ClientMessageId, ct).ConfigureAwait(false);
            _uploads.TryRemove(uploadId, out _);
        }
        finally
        {
            state.Gate.Release();
        }

        // Рассылка после освобождения семафора: подписчики не ждут завершения транзакции.
        if (dto is not null)
        {
            var payload = JsonDefaults.Serialize(new { type = WsMessageTypes.MessageNew, message = dto });
            await _connections.BroadcastToGroupAsync(state.GroupId, payload, ct).ConfigureAwait(false);
            await _sync.NotifyNewMessageUnreadAsync(state.GroupId, memberIds, userId, ct).ConfigureAwait(false);
        }

        _logger.LogInformation("Файл {FileName} ({Size} байт) загружен пользователем {UserId}: сообщение {MessageId}, вложение {AttachmentId}",
            state.FileName, state.Size, userId, messageId, attachmentId);
        return (dto, null);
    }

    /// <summary>Найти вложение для скачивания и проверить права доступа.</summary>
    public async Task<(AttachmentRow? Attachment, string? FullPath, string? Error)> GetForDownloadAsync(long userId, bool isAdmin, long attachmentId, CancellationToken ct = default)
    {
        var attachment = await _attachments.GetByIdAsync(attachmentId, ct).ConfigureAwait(false);
        if (attachment is null) return (null, null, ErrorKeys.AttachmentNotFound);

        if (attachment.GroupId is long groupId && !isAdmin)
        {
            if (!await _groups.IsMemberAsync(groupId, userId, ct).ConfigureAwait(false))
                return (null, null, ErrorKeys.NotGroupMember);
        }

        var fullPath = Path.Combine(_filesRoot, attachment.StoredPath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(fullPath)) return (null, null, ErrorKeys.AttachmentNotFound);
        return (attachment, fullPath, null);
    }

    /// <summary>Построить MessageDto файлового сообщения (вложение + статусы + реакции).</summary>
    private async Task<MessageDto?> BuildMessageDtoAsync(long messageId, long viewerId, string? clientMessageId, CancellationToken ct)
    {
        var row = await _messages.GetByIdAsync(messageId, ct).ConfigureAwait(false);
        if (row is null) return null;

        var attachment = row.AttachmentId is long attId
            ? await _attachments.GetByIdAsync(attId, ct).ConfigureAwait(false)
            : null;

        var (receipts, status) = await _receipts.GetForDtoAsync(row.Id, row.UserId, ct).ConfigureAwait(false);
        var user = await _users.GetByIdAsync(viewerId, ct).ConfigureAwait(false);

        return new MessageDto
        {
            Id = row.Id,
            GroupId = row.GroupId,
            UserId = row.UserId,
            UserName = user?.DisplayName ?? user?.Username,
            Kind = row.Kind,
            Text = row.Text,
            CreatedAt = row.CreatedAt,
            Attachment = attachment is null ? null : DtoMapper.ToDto(attachment),
            Receipts = receipts,
            Status = status,
            Reactions = new List<ReactionDto>(),
            ClientMessageId = clientMessageId
        };
    }

    /// <summary>Количество чанков файла (для пустого файла — 0).</summary>
    private static int ChunkCount(UploadState state) =>
        (int)((state.Size + state.ChunkSize - 1) / state.ChunkSize);

    /// <summary>Непрерывный префикс принятых байт: сумма размеров чанков от 0 до первого пропуска.</summary>
    private static long ComputeReceivedBytes(UploadState state)
    {
        long received = 0;
        var count = ChunkCount(state);
        for (var i = 0; i < count; i++)
        {
            if (!state.Received.Contains(i)) break;
            received += Math.Min(state.ChunkSize, state.Size - (long)i * state.ChunkSize);
        }
        return received;
    }

    /// <summary>Убрать состояния загрузок старше суток вместе с их .part (клиент давно ушёл).</summary>
    private void DropExpiredUploads()
    {
        var threshold = DateTime.UtcNow.AddHours(-24);
        foreach (var pair in _uploads)
        {
            if (pair.Value.CreatedUtc > threshold) continue;
            if (!_uploads.TryRemove(pair.Key, out var state)) continue;
            TryDelete(state.PartPath);
        }
    }

    /// <summary>Безопасное имя файла: только имя без каталогов, не пустое и не "."/"..".</summary>
    private static string? SanitizeFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var name = Path.GetFileName(fileName.Trim());
        if (string.IsNullOrEmpty(name) || name is "." or "..") return null;
        foreach (var ch in Path.GetInvalidFileNameChars())
            name = name.Replace(ch, '_');
        if (name.Length > 255) name = name[..255];
        return name.Length == 0 ? null : name;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* файл мог быть уже удалён или занят — не критично */ }
    }

    /// <summary>Состояние незавершённой загрузки в памяти.</summary>
    private sealed class UploadState
    {
        public string Id { get; init; } = "";
        public long UserId { get; init; }
        public long GroupId { get; init; }
        public string FileName { get; init; } = "";
        public long Size { get; init; }
        public string Sha256 { get; init; } = "";
        public bool IsDirectory { get; init; }
        public string? Text { get; init; }
        public string? ClientMessageId { get; init; }
        public int ChunkSize { get; init; }
        public string PartPath { get; init; } = "";
        public DateTime CreatedUtc { get; init; }
        public HashSet<int> Received { get; } = new();
        public SemaphoreSlim Gate { get; } = new(1, 1);
    }
}
