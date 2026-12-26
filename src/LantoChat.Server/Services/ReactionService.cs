using LantoChat.Server.Storage;
using LantoChat.Shared;

namespace LantoChat.Server.Services;

/// <summary>Бизнес-логика реакций: toggle и агрегация по эмодзи.</summary>
public sealed class ReactionService
{
    /// <summary>Максимальная длина эмодзи (составные эмодзи с ZWJ-последовательностями).</summary>
    private const int MaxEmojiLength = 64;

    private readonly ReactionRepository _reactions;
    private readonly MessageRepository _messages;
    private readonly GroupRepository _groups;

    public ReactionService(ReactionRepository reactions, MessageRepository messages, GroupRepository groups)
    {
        _reactions = reactions;
        _messages = messages;
        _groups = groups;
    }

    /// <summary>Сгруппировать реакции по эмодзи: сначала популярные, затем по порядку появления.</summary>
    public static List<ReactionGroupDto> Group(IReadOnlyList<ReactionRow> rows) =>
        rows
            .GroupBy(r => r.Emoji)
            .Select(g => new ReactionGroupDto
            {
                Emoji = g.Key,
                Count = g.Count(),
                UserIds = g.OrderBy(r => r.CreatedAt).ThenBy(r => r.UserId).Select(r => r.UserId).ToList()
            })
            .OrderByDescending(g => g.Count)
            .ThenBy(g => g.UserIds.Count > 0 ? rows.First(r => r.Emoji == g.Emoji).CreatedAt : "")
            .ToList();

    /// <summary>Реакции сообщения для MessageDto (Mine — относительно viewerId).</summary>
    public async Task<List<ReactionDto>> GetForDtoAsync(long messageId, long? viewerId, CancellationToken ct = default)
    {
        var rows = await _reactions.GetForMessageAsync(messageId, ct).ConfigureAwait(false);
        return Group(rows)
            .Select(g => new ReactionDto
            {
                Emoji = g.Emoji,
                Count = g.Count,
                Mine = viewerId.HasValue && g.UserIds.Contains(viewerId.Value)
            })
            .ToList();
    }

    /// <summary>Переключить реакцию. Возвращает агрегированный список реакций для рассылки.</summary>
    public async Task<ReactionToggleResult> ToggleAsync(long userId, long messageId, string? emoji, CancellationToken ct = default)
    {
        emoji = (emoji ?? "").Trim();
        if (emoji.Length == 0 || emoji.Length > MaxEmojiLength)
            return ReactionToggleResult.Fail(ErrorKeys.ValidationFailed);

        var message = await _messages.GetByIdAsync(messageId, ct).ConfigureAwait(false);
        if (message is null || message.DeletedAt is not null)
            return ReactionToggleResult.Fail(ErrorKeys.MessageNotFound);

        if (!await _groups.IsMemberAsync(message.GroupId, userId, ct).ConfigureAwait(false))
            return ReactionToggleResult.Fail(ErrorKeys.NotGroupMember);

        // Системные события не поддерживают реакции.
        if (message.Kind == "system")
            return ReactionToggleResult.Fail(ErrorKeys.ValidationFailed);

        await _reactions.ToggleAsync(messageId, userId, emoji, TimeUtil.NowIso(), ct).ConfigureAwait(false);
        var rows = await _reactions.GetForMessageAsync(messageId, ct).ConfigureAwait(false);
        return ReactionToggleResult.Success(message.GroupId, Group(rows));
    }
}

/// <summary>Результат переключения реакции.</summary>
public sealed class ReactionToggleResult
{
    public long GroupId { get; init; }
    public List<ReactionGroupDto>? Reactions { get; init; }
    public string? Error { get; init; }

    public static ReactionToggleResult Fail(string error) => new() { Error = error };
    public static ReactionToggleResult Success(long groupId, List<ReactionGroupDto> reactions) =>
        new() { GroupId = groupId, Reactions = reactions };
}
