using System.Globalization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using LantoChat.Client.Services;
using LantoChat.Shared;

namespace LantoChat.Client.ViewModels;

/// <summary>
/// Пользователь в правой панели: имя, роль, телефоны, аватар, статус присутствия.
/// </summary>
public sealed partial class MemberItemViewModel : ObservableObject
{
    private static LocalizationService Loc => LocalizationService.Instance;

    public MemberItemViewModel(UserDto dto)
    {
        Id = dto.Id;
        User = dto;
        Apply(dto);
    }

    public long Id { get; }
    public UserDto User { get; private set; }

    [ObservableProperty]
    private string _displayName = "";

    [ObservableProperty]
    private string _presence = "offline";

    [ObservableProperty]
    private string? _lastSeenAt;

    [ObservableProperty]
    private string _username = "";

    [ObservableProperty]
    private string _roleText = "";

    [ObservableProperty]
    private string _mobilePhoneLine = "";

    [ObservableProperty]
    private string _workPhoneLine = "";

    [ObservableProperty]
    private string _avatarEmoji = "";

    [ObservableProperty]
    private ImageSource? _avatarImage;

    private bool _hasAvatarPhoto;
    private string? _avatarUpdatedAt;

    public bool HasAvatarPhoto => _hasAvatarPhoto;
    public string? AvatarUpdatedAt => _avatarUpdatedAt;
    public bool HasMobilePhone => MobilePhoneLine.Length > 0;
    public bool HasWorkPhone => WorkPhoneLine.Length > 0;
    public bool ShowAvatarPhoto => HasAvatarPhoto && AvatarImage is not null;
    public bool ShowAvatarEmoji => !ShowAvatarPhoto && !string.IsNullOrWhiteSpace(AvatarEmoji);
    public bool ShowAvatarPlaceholder => !ShowAvatarPhoto && !ShowAvatarEmoji;
    public string AvatarFallbackLetter => string.IsNullOrWhiteSpace(DisplayName) ? "?" : DisplayName.Trim()[..1].ToUpperInvariant();

    /// <summary>В сети (зелёная точка).</summary>
    public bool IsOnline => Presence == "online";

    /// <summary>Отошёл (жёлтая точка).</summary>
    public bool IsAway => Presence == "away";

    /// <summary>Не в сети (без знака).</summary>
    public bool IsOffline => Presence == "offline";

    /// <summary>Показывать индикатор статуса: онлайн — зелёный кружок, отошёл — жёлтый, оффлайн — без знака.</summary>
    public bool ShowPresenceDot => !IsOffline;

    /// <summary>Текст статуса присутствия.</summary>
    public string PresenceText => Presence switch
    {
        "online" => Loc["presence.online"],
        "away" => Loc["presence.away"],
        _ => Loc["presence.offline"]
    };

    /// <summary>Тултип: «Имя — в сети» / «Имя — отошёл» / «Имя — не в сети (был в 14:32)».</summary>
    public string Tooltip
    {
        get
        {
            var text = $"{DisplayName} — {PresenceText}";
            if (IsOffline && !string.IsNullOrEmpty(LastSeenAt))
            {
                var seen = FormatLastSeen(LastSeenAt);
                if (seen.Length > 0) text += $" ({Loc.Format("presence.last_seen", seen)})";
            }
            return text;
        }
    }

    /// <summary>Обновить данные из DTO пользователя.</summary>
    public void Apply(UserDto dto)
    {
        User = dto;
        DisplayName = string.IsNullOrEmpty(dto.DisplayName) ? dto.Username : dto.DisplayName;
        Username = dto.Username;
        RoleText = Loc[dto.Role == "admin" ? "profile.role.admin" : "profile.role.user"];
        MobilePhoneLine = string.IsNullOrWhiteSpace(dto.MobilePhone)
            ? ""
            : Loc.Format("profile.phone.mobile_value", dto.MobilePhone);
        WorkPhoneLine = string.IsNullOrWhiteSpace(dto.WorkPhone)
            ? ""
            : Loc.Format("profile.phone.work_value", dto.WorkPhone);
        _hasAvatarPhoto = dto.HasAvatarPhoto;
        _avatarUpdatedAt = dto.AvatarUpdatedAt;
        AvatarEmoji = dto.AvatarEmoji ?? "";
        if (!dto.HasAvatarPhoto) AvatarImage = null;
        Presence = dto.Presence ?? "offline";
        LastSeenAt = dto.LastSeenAt;
        OnPropertyChanged(nameof(User));
        OnPropertyChanged(nameof(HasAvatarPhoto));
        OnPropertyChanged(nameof(AvatarUpdatedAt));
        OnPropertyChanged(nameof(ShowAvatarPhoto));
        OnPropertyChanged(nameof(ShowAvatarEmoji));
        OnPropertyChanged(nameof(ShowAvatarPlaceholder));
        OnPropertyChanged(nameof(AvatarFallbackLetter));
        OnPropertyChanged(nameof(HasMobilePhone));
        OnPropertyChanged(nameof(HasWorkPhone));
        RaisePresence();
    }

    /// <summary>Установить загруженное фото-аватар (из кэша или с сервера).</summary>
    public void SetAvatarImage(ImageSource? image) => AvatarImage = image;

    /// <summary>Обновить присутствие по событию presence_changed.</summary>
    public void ApplyPresence(string presence, string? lastSeenAt)
    {
        Presence = presence;
        if (lastSeenAt is not null) LastSeenAt = lastSeenAt;
        RaisePresence();
    }

    /// <summary>Пересчитать локализованные строки после смены языка.</summary>
    public void RefreshLocalization()
    {
        RoleText = Loc[User.Role == "admin" ? "profile.role.admin" : "profile.role.user"];
        MobilePhoneLine = string.IsNullOrWhiteSpace(User.MobilePhone)
            ? ""
            : Loc.Format("profile.phone.mobile_value", User.MobilePhone);
        WorkPhoneLine = string.IsNullOrWhiteSpace(User.WorkPhone)
            ? ""
            : Loc.Format("profile.phone.work_value", User.WorkPhone);
        OnPropertyChanged(nameof(PresenceText));
        OnPropertyChanged(nameof(Tooltip));
    }

    private void RaisePresence()
    {
        OnPropertyChanged(nameof(IsOnline));
        OnPropertyChanged(nameof(IsAway));
        OnPropertyChanged(nameof(IsOffline));
        OnPropertyChanged(nameof(ShowPresenceDot));
        OnPropertyChanged(nameof(PresenceText));
        OnPropertyChanged(nameof(Tooltip));
    }

    partial void OnAvatarImageChanged(ImageSource? value)
    {
        OnPropertyChanged(nameof(ShowAvatarPhoto));
        OnPropertyChanged(nameof(ShowAvatarEmoji));
        OnPropertyChanged(nameof(ShowAvatarPlaceholder));
    }

    partial void OnAvatarEmojiChanged(string value)
    {
        OnPropertyChanged(nameof(ShowAvatarEmoji));
        OnPropertyChanged(nameof(ShowAvatarPlaceholder));
    }

    partial void OnDisplayNameChanged(string value) => OnPropertyChanged(nameof(AvatarFallbackLetter));
    partial void OnMobilePhoneLineChanged(string value) => OnPropertyChanged(nameof(HasMobilePhone));
    partial void OnWorkPhoneLineChanged(string value) => OnPropertyChanged(nameof(HasWorkPhone));

    /// <summary>Время последнего визита: сегодня — «HH:mm», иначе «dd.MM HH:mm».</summary>
    private static string FormatLastSeen(string? iso)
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
