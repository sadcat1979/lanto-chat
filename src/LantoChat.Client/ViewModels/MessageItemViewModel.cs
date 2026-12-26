using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LantoChat.Client.Services;
using LantoChat.Shared;

namespace LantoChat.Client.ViewModels;

/// <summary>
/// Сообщение в ленте: автор, текст (для системных событий — локализованный), время,
/// статус доставки/прочтения (✓ / ✓✓) и состояние оптимистичной отправки.
/// </summary>
public sealed partial class MessageItemViewModel : ObservableObject
{
    private static LocalizationService Loc => LocalizationService.Instance;

    private readonly long _currentUserId;

    public MessageItemViewModel(MessageDto dto, long currentUserId, bool pending = false)
    {
        _currentUserId = currentUserId;
        IsPending = pending;
        Apply(dto);
    }

    /// <summary>Идентификатор сообщения на сервере (0, пока сообщение не подтверждено).</summary>
    public long Id { get; private set; }

    public long GroupId { get; private set; }
    public long? UserId { get; private set; }
    public string? ClientMessageId { get; private set; }

    /// <summary>Тип сообщения: text / system / file.</summary>
    public string Kind { get; private set; } = "text";

    [ObservableProperty]
    private string _author = "";

    [ObservableProperty]
    private string _text = "";

    [ObservableProperty]
    private string _time = "";

    [ObservableProperty]
    private string? _status;

    [ObservableProperty]
    private bool _isOwn;

    [ObservableProperty]
    private bool _isSystem;

    [ObservableProperty]
    private bool _isPending;

    [ObservableProperty]
    private bool _isFailed;

    /// <summary>Исходный DTO (нужен следующим этапам: вложения, реакции).</summary>
    public MessageDto? Dto { get; private set; }

    /// <summary>Символ статуса: ✓ (отправлено) или ✓✓ (доставлено/прочитано).</summary>
    public string StatusGlyph => Status switch
    {
        "read" => "✓✓",
        "delivered" => "✓✓",
        "sent" => "✓",
        _ => ""
    };

    /// <summary>Статус «прочитано» (для подсветки ✓✓ синим).</summary>
    public bool IsRead => Status == "read";

    /// <summary>Показывать ли статус (только свои обычные сообщения).</summary>
    public bool HasStatus => IsOwn && !IsSystem && !IsPending && !IsFailed && !string.IsNullOrEmpty(StatusGlyph);

    /// <summary>Подпись состояния оптимистичной отправки.</summary>
    public string PendingText => IsFailed ? Loc["message.failed"] : IsPending ? Loc["message.pending"] : "";

    /// <summary>Показывать подпись состояния отправки.</summary>
    public bool HasPendingText => IsPending || IsFailed;

    /// <summary>Получить/обновить данные из DTO сервера (подтверждение оптимистичного сообщения).</summary>
    public void Apply(MessageDto dto)
    {
        Dto = dto;
        Id = dto.Id;
        GroupId = dto.GroupId;
        UserId = dto.UserId;
        ClientMessageId = dto.ClientMessageId;
        Kind = dto.Kind;
        IsSystem = dto.Kind == "system";
        IsOwn = dto.UserId == _currentUserId;

        Author = string.IsNullOrEmpty(dto.UserName) ? Loc["main.unknown_user"] : dto.UserName;
        if (IsSystem)
        {
            Text = FormatSystemEvent(dto.SystemEvent, Author);
        }
        else
        {
            Text = dto.Text ?? "";
        }

        Time = FormatTime(dto.CreatedAt);
        Status = dto.Status;

        if (dto.Id > 0)
        {
            IsPending = false;
            IsFailed = false;
        }

        OnPropertyChanged(nameof(StatusGlyph));
        OnPropertyChanged(nameof(IsRead));
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(PendingText));
        OnPropertyChanged(nameof(HasPendingText));
    }

    /// <summary>Обновить статус сообщения (message_status_changed).</summary>
    public void ApplyStatus(string? status)
    {
        Status = status;
        OnPropertyChanged(nameof(StatusGlyph));
        OnPropertyChanged(nameof(IsRead));
        OnPropertyChanged(nameof(HasStatus));
    }

    /// <summary>Отметить сообщение как неотправленное (сервер вернул error).</summary>
    public void MarkFailed()
    {
        IsPending = false;
        IsFailed = true;
        OnPropertyChanged(nameof(PendingText));
        OnPropertyChanged(nameof(HasPendingText));
        OnPropertyChanged(nameof(HasStatus));
    }

    /// <summary>Пересчитать локализованные строки после смены языка.</summary>
    public void RefreshLocalization()
    {
        if (Dto is not null)
        {
            Author = string.IsNullOrEmpty(Dto.UserName) ? Loc["main.unknown_user"] : Dto.UserName;
            if (IsSystem) Text = FormatSystemEvent(Dto.SystemEvent, Author);
        }
        OnPropertyChanged(nameof(PendingText));
    }

    /// <summary>Локализованный текст системного события с именем автора.</summary>
    private static string FormatSystemEvent(string? systemEvent, string author)
    {
        var key = systemEvent switch
        {
            SystemEvents.GroupCreated => "system.group_created",
            SystemEvents.UserJoined => "system.user_joined",
            SystemEvents.UserLeft => "system.user_left",
            SystemEvents.MemberAdded => "system.member_added",
            SystemEvents.MemberRemoved => "system.member_removed",
            _ => "system.unknown"
        };
        return key == "system.unknown" ? Loc[key] : Loc.Format(key, author);
    }

    /// <summary>Время сообщения: сегодня — «HH:mm», в другой день — «dd.MM HH:mm».</summary>
    private static string FormatTime(string? iso)
    {
        if (!DateTime.TryParse(iso, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
            return "";
        var local = utc.ToLocalTime();
        return local.Date == DateTime.Today
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);
    }
}
