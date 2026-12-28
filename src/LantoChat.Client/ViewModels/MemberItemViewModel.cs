using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LantoChat.Client.Services;
using LantoChat.Shared;

namespace LantoChat.Client.ViewModels;

/// <summary>
/// Участник чата в шапке: имя, цветная точка присутствия (online — зелёная, away — жёлтая,
/// offline — серая) и тултип «в сети / отошёл / не в сети, был в …».
/// </summary>
public sealed partial class MemberItemViewModel : ObservableObject
{
    private static LocalizationService Loc => LocalizationService.Instance;

    public MemberItemViewModel(UserDto dto)
    {
        Id = dto.Id;
        Apply(dto);
    }

    public long Id { get; }

    [ObservableProperty]
    private string _displayName = "";

    [ObservableProperty]
    private string _presence = "offline";

    [ObservableProperty]
    private string? _lastSeenAt;

    /// <summary>В сети (зелёная точка).</summary>
    public bool IsOnline => Presence == "online";

    /// <summary>Отошёл (жёлтая точка).</summary>
    public bool IsAway => Presence == "away";

    /// <summary>Не в сети (серая точка).</summary>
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
        DisplayName = string.IsNullOrEmpty(dto.DisplayName) ? dto.Username : dto.DisplayName;
        Presence = dto.Presence ?? "offline";
        LastSeenAt = dto.LastSeenAt;
        RaisePresence();
    }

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
