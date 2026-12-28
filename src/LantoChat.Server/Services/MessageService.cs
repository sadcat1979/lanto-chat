using LantoChat.Server.Storage;
using LantoChat.Shared;

namespace LantoChat.Server.Services;

/// <summary>
/// Бизнес-логика сообщений: отправка, история, системные события групп.
/// Доступ к сообщениям группы есть только у её участников.
/// </summary>
public sealed class MessageService
{
    /// <summary>Максимальная длина текста сообщения.</summary>
    public const int MaxTextLength = 8000;

    private readonly MessageRepository _messages;
    private readonly GroupRepository _groups;
    private readonly UserRepository _users;
    private readonly ReceiptService _receipts;
    private readonly ReactionService _reactions;
    private readonly AttachmentRepository _attachments;

    public MessageService(MessageRepository messages, GroupRepository groups, UserRepository users, ReceiptService receipts, ReactionService reactions, AttachmentRepository attachments)
    {
        _messages = messages;
        _groups = groups;
        _users = users;
        _receipts = receipts;
        _reactions = reactions;
        _attachments = attachments;
    }

    /// <summary>Отправить текстовое сообщение в группу.</summary>
    public async Task<(MessageDto? Message, string? Error)> SendTextAsync(long userId, long groupId, string? text, string? clientMessageId, CancellationToken ct = default)
    {
        text = text?.Trim() ?? "";
        if (text.Length == 0 || text.Length > MaxTextLength) return (null, ErrorKeys.ValidationFailed);

        if (await _groups.GetByIdAsync(groupId, ct).ConfigureAwait(false) is null) return (null, ErrorKeys.GroupNotFound);
        if (!await _groups.IsMemberAsync(groupId, userId, ct).ConfigureAwait(false)) return (null, ErrorKeys.NotGroupMember);

        var id = await _messages.InsertAsync(new MessageRow
        {
            GroupId = groupId,
            UserId = userId,
            Kind = "text",
            Text = text,
            CreatedAt = TimeUtil.NowIso()
        }, ct).ConfigureAwait(false);

        // Начальные статусы: отправитель — read, остальные участники — sent.
        var memberIds = await _groups.GetMemberIdsAsync(groupId, ct).ConfigureAwait(false);
        await _receipts.CreateForMessageAsync(id, userId, memberIds, ct).ConfigureAwait(false);

        var dto = await BuildDtoAsync(id, userId, ct).ConfigureAwait(false);
        if (dto is not null) dto.ClientMessageId = clientMessageId;
        return (dto, null);
    }

    /// <summary>Создать системное сообщение группы (например, user_joined).</summary>
    public async Task<MessageDto?> CreateSystemMessageAsync(long groupId, long? userId, string systemEvent, CancellationToken ct = default)
    {
        var id = await _messages.InsertAsync(new MessageRow
        {
            GroupId = groupId,
            UserId = userId,
            Kind = "system",
            SystemEvent = systemEvent,
            CreatedAt = TimeUtil.NowIso()
        }, ct).ConfigureAwait(false);
        return await BuildDtoAsync(id, null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Удалить сообщение (мягко, deleted_at): автор сообщения или администратор.
    /// Системные сообщения удалять нельзя. Возвращает ключ ошибки или null при успехе.
    /// </summary>
    public async Task<string?> DeleteAsync(long userId, long groupId, long messageId, bool isAdmin, CancellationToken ct = default)
    {
        var row = await _messages.GetByIdAsync(messageId, ct).ConfigureAwait(false);
        if (row is null || row.GroupId != groupId) return ErrorKeys.MessageNotFound;
        if (row.Kind == "system") return ErrorKeys.Forbidden;
        if (!isAdmin && row.UserId != userId) return ErrorKeys.Forbidden;

        await _messages.SoftDeleteAsync(messageId, ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Изменить текст собственного текстового сообщения. Редактировать можно только
    /// подтверждённые, неудалённые сообщения вида text; администратор не может
    /// редактировать чужие сообщения (но может удалить их).
    /// </summary>
    public async Task<(MessageDto? Message, string? Error)> EditTextAsync(
        long userId, long groupId, long messageId, string? text, CancellationToken ct = default)
    {
        text = text?.Trim() ?? "";
        if (text.Length == 0 || text.Length > MaxTextLength) return (null, ErrorKeys.ValidationFailed);

        if (await _groups.GetByIdAsync(groupId, ct).ConfigureAwait(false) is null) return (null, ErrorKeys.GroupNotFound);
        if (!await _groups.IsMemberAsync(groupId, userId, ct).ConfigureAwait(false)) return (null, ErrorKeys.NotGroupMember);

        var row = await _messages.GetByIdAsync(messageId, ct).ConfigureAwait(false);
        if (row is null || row.GroupId != groupId || row.DeletedAt is not null) return (null, ErrorKeys.MessageNotFound);
        if (row.Kind != "text" || row.UserId != userId) return (null, ErrorKeys.Forbidden);

        var editedAt = TimeUtil.NowIso();
        if (!await _messages.UpdateTextAsync(messageId, text, editedAt, ct).ConfigureAwait(false))
            return (null, ErrorKeys.MessageNotFound);

        return (await BuildDtoAsync(messageId, userId, ct).ConfigureAwait(false), null);
    }

    /// <summary>Построить DTO сообщения по его идентификатору (viewerId нужен для поля Mine у реакций).</summary>
    public async Task<MessageDto?> BuildDtoAsync(long messageId, long? viewerId = null, CancellationToken ct = default)
    {
        var row = await _messages.GetByIdAsync(messageId, ct).ConfigureAwait(false);
        return row is null ? null : await ToDtoAsync(row, viewerId, ct).ConfigureAwait(false);
    }

    /// <summary>История сообщений группы с пагинацией по beforeId.</summary>
    public async Task<(HistoryResponse? Response, string? Error)> GetHistoryAsync(long groupId, long userId, long? beforeId, int limit, CancellationToken ct = default)
    {
        if (limit <= 0) limit = 50;
        if (limit > 100) limit = 100;

        if (await _groups.GetByIdAsync(groupId, ct).ConfigureAwait(false) is null) return (null, ErrorKeys.GroupNotFound);
        if (!await _groups.IsMemberAsync(groupId, userId, ct).ConfigureAwait(false)) return (null, ErrorKeys.NotGroupMember);

        // Берём на одно сообщение больше лимита, чтобы понять, есть ли ещё старые.
        var rows = await _messages.GetHistoryDescAsync(groupId, beforeId, limit + 1, ct).ConfigureAwait(false);
        var hasMore = rows.Count > limit;
        if (hasMore) rows = rows.Take(limit).ToList();
        rows.Reverse();

        var list = new List<MessageDto>(rows.Count);
        foreach (var row in rows)
            list.Add(await ToDtoAsync(row, userId, ct).ConfigureAwait(false));

        return (new HistoryResponse { Messages = list, HasMore = hasMore }, null);
    }

    /// <summary>Преобразовать строку БД в MessageDto (автор, статусы, реакции).</summary>
    private async Task<MessageDto> ToDtoAsync(MessageRow row, long? viewerId, CancellationToken ct)
    {
        var dto = new MessageDto
        {
            Id = row.Id,
            GroupId = row.GroupId,
            UserId = row.UserId,
            Kind = row.Kind,
            Text = row.Text,
            SystemEvent = row.SystemEvent,
            CreatedAt = row.CreatedAt,
            EditedAt = row.EditedAt,
            Receipts = new List<ReceiptDto>(),
            Reactions = new List<ReactionDto>()
        };

        if (row.UserId is long userId)
        {
            var user = await _users.GetByIdAsync(userId, ct).ConfigureAwait(false);
            dto.UserName = user?.DisplayName ?? user?.Username;
        }

        // Вложение файлового сообщения.
        if (row.AttachmentId is long attachmentId)
        {
            var attachment = await _attachments.GetByIdAsync(attachmentId, ct).ConfigureAwait(false);
            if (attachment is not null) dto.Attachment = DtoMapper.ToDto(attachment);
        }

        // Статусы доставки/прочтения и реакции (у системных событий их нет).
        if (row.Kind != "system")
        {
            var (receipts, status) = await _receipts.GetForDtoAsync(row.Id, row.UserId, ct).ConfigureAwait(false);
            dto.Receipts = receipts;
            dto.Status = status;
            dto.Reactions = await _reactions.GetForDtoAsync(row.Id, viewerId, ct).ConfigureAwait(false);
        }
        return dto;
    }
}
