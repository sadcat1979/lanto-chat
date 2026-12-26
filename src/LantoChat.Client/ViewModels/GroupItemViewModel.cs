using CommunityToolkit.Mvvm.ComponentModel;
using LantoChat.Client.Services;
using LantoChat.Shared;

namespace LantoChat.Client.ViewModels;

/// <summary>Чат в списке групп: локализованное имя (для системной группы), «онлайн: N/M», непрочитанные.</summary>
public sealed partial class GroupItemViewModel : ObservableObject
{
    private static LocalizationService Loc => LocalizationService.Instance;

    public GroupItemViewModel(GroupDto dto)
    {
        Id = dto.Id;
        Update(dto);
    }

    /// <summary>Идентификатор группы.</summary>
    public long Id { get; }

    [ObservableProperty]
    private string? _name;

    [ObservableProperty]
    private string? _systemKey;

    [ObservableProperty]
    private bool _isSystem;

    [ObservableProperty]
    private int _memberCount;

    [ObservableProperty]
    private int _onlineCount;

    [ObservableProperty]
    private int _unreadCount;

    /// <summary>Отображаемое имя: у системной группы — локализованная подпись по system_key.</summary>
    public string DisplayName
    {
        get
        {
            if (IsSystem)
            {
                if (string.Equals(SystemKey, "general", StringComparison.OrdinalIgnoreCase))
                    return Loc["group.general"];
                return string.IsNullOrEmpty(Name) ? SystemKey ?? "" : Name;
            }
            return Name ?? "";
        }
    }

    /// <summary>Строка «онлайн: N/M».</summary>
    public string OnlineText => Loc.Format("group.online_format", OnlineCount, MemberCount);

    /// <summary>Есть ли непрочитанные сообщения (бейдж в списке чатов).</summary>
    public bool HasUnread => UnreadCount > 0;

    /// <summary>Обновить данные из DTO сервера.</summary>
    public void Update(GroupDto dto)
    {
        Name = dto.Name;
        SystemKey = dto.SystemKey;
        IsSystem = dto.IsSystem;
        MemberCount = dto.MemberCount;
        OnlineCount = dto.OnlineCount;
        UnreadCount = dto.UnreadCount;
    }

    /// <summary>Пересчитать локализованные строки после смены языка.</summary>
    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(OnlineText));
    }

    partial void OnNameChanged(string? value) => OnPropertyChanged(nameof(DisplayName));
    partial void OnSystemKeyChanged(string? value) => OnPropertyChanged(nameof(DisplayName));
    partial void OnIsSystemChanged(bool value) => OnPropertyChanged(nameof(DisplayName));
    partial void OnMemberCountChanged(int value) => OnPropertyChanged(nameof(OnlineText));
    partial void OnOnlineCountChanged(int value) => OnPropertyChanged(nameof(OnlineText));
    partial void OnUnreadCountChanged(int value) => OnPropertyChanged(nameof(HasUnread));
}
