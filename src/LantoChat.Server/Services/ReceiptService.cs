using LantoChat.Server.Storage;
using LantoChat.Shared;

namespace LantoChat.Server.Services;

/// <summary>
/// Статусы сообщений: sent (сохранено на сервере) → delivered (клиент получил) → read (клиент показал).
/// Статус агрегируется по участникам группы: сообщение «прочитано», когда его прочитали все,
/// и «доставлено», когда доставлено всем.
/// </summary>
public sealed class ReceiptService
{
    private readonly ReceiptRepository _receipts;
    private readonly MessageRepository _messages;
    private readonly GroupRepository _groups;

    public ReceiptService(ReceiptRepository receipts, MessageRepository messages, GroupRepository groups)
    {
        _receipts = receipts;
        _messages = messages;
        _groups = groups;
    }

    /// <summary>Создать начальные статусы для нового сообщения: отправитель — read, остальные — sent.</summary>
    public async Task CreateForMessageAsync(long messageId, long senderId, IEnumerable<long> memberIds, CancellationToken ct = default)
    {
        var now = TimeUtil.NowIso();
        var rows = memberIds
            .Distinct()
            .Select(uid => new ReceiptRow
            {
                MessageId = messageId,
                UserId = uid,
                Status = uid == senderId ? "read" : "sent",
                UpdatedAt = now
            })
            .ToList();
        await _receipts.InsertBatchAsync(rows, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Агрегированный статус сообщения для отправителя:
    /// read — прочитали все остальные участники, delivered — доставлено всем, иначе sent.
    /// </summary>
    public static string ComputeAggregate(IReadOnlyList<ReceiptRow> receipts, long? senderId)
    {
        var others = receipts.Where(r => r.UserId != senderId).ToList();
        if (others.Count == 0) return "sent";
        if (others.All(r => r.Status == "read")) return "read";
        if (others.All(r => r.Status is "delivered" or "read")) return "delivered";
        return "sent";
    }

    /// <summary>Статусы сообщения в DTO.</summary>
    public static List<ReceiptDto> ToDto(IReadOnlyList<ReceiptRow> rows) =>
        rows.Select(r => new ReceiptDto { UserId = r.UserId, Status = r.Status, UpdatedAt = r.UpdatedAt }).ToList();

    /// <summary>Получить статусы и агрегат для сообщения.</summary>
    public async Task<(List<ReceiptDto> Receipts, string? Status)> GetForDtoAsync(long messageId, long? senderId, CancellationToken ct = default)
    {
        var rows = await _receipts.GetForMessageAsync(messageId, ct).ConfigureAwait(false);
        return (ToDto(rows), rows.Count == 0 ? null : ComputeAggregate(rows, senderId));
    }

    /// <summary>Обработать ACK клиента (delivered/read). Возвращает изменённые статусы для рассылки.</summary>
    public async Task<AckResult> AckAsync(long userId, long messageId, string? status, CancellationToken ct = default)
    {
        status = (status ?? "").Trim().ToLowerInvariant();
        if (status != "delivered" && status != "read")
            return AckResult.Fail(ErrorKeys.ValidationFailed);

        var message = await _messages.GetByIdAsync(messageId, ct).ConfigureAwait(false);
        if (message is null || message.DeletedAt is not null)
            return AckResult.Fail(ErrorKeys.MessageNotFound);

        if (!await _groups.IsMemberAsync(message.GroupId, userId, ct).ConfigureAwait(false))
            return AckResult.Fail(ErrorKeys.NotGroupMember);

        // Системные события не имеют статусов доставки.
        if (message.Kind == "system")
            return AckResult.NoChange(message.GroupId);

        var changed = await _receipts.UpsertStatusAsync(messageId, userId, status, TimeUtil.NowIso(), ct).ConfigureAwait(false);
        if (!changed)
            return AckResult.NoChange(message.GroupId);

        var receipts = await _receipts.GetForMessageAsync(messageId, ct).ConfigureAwait(false);
        var aggregate = ComputeAggregate(receipts, message.UserId);
        return AckResult.Success(message.GroupId, receipts, aggregate);
    }
}

/// <summary>Результат обработки ACK.</summary>
public sealed class AckResult
{
    public bool Changed { get; init; }
    public long GroupId { get; init; }
    public List<ReceiptRow>? Receipts { get; init; }
    public string? Aggregate { get; init; }
    public string? Error { get; init; }

    public static AckResult Fail(string error) => new() { Error = error };
    public static AckResult NoChange(long groupId) => new() { GroupId = groupId };
    public static AckResult Success(long groupId, List<ReceiptRow> receipts, string aggregate) =>
        new() { Changed = true, GroupId = groupId, Receipts = receipts, Aggregate = aggregate };
}
