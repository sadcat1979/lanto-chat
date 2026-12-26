using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LantoChat.Client.Services;
using LantoChat.Shared;

namespace LantoChat.Client.ViewModels;

/// <summary>
/// Строка списка сессий пользователя в окне профиля: машина, IP, ОС, версия клиента,
/// время подключения, последняя активность и последняя клиентская очистка.
/// </summary>
public sealed partial class SessionItemViewModel : ObservableObject
{
    private static LocalizationService Loc => LocalizationService.Instance;

    public SessionItemViewModel(SessionDto dto, string? currentSessionId, bool canTerminate = false)
    {
        Id = dto.Id;
        IsCurrent = !string.IsNullOrEmpty(currentSessionId) && dto.Id == currentSessionId;
        ComputerName = string.IsNullOrWhiteSpace(dto.ComputerName) ? "—" : dto.ComputerName!;
        IpAddress = string.IsNullOrWhiteSpace(dto.IpAddress) ? "—" : dto.IpAddress!;
        OsVersion = string.IsNullOrWhiteSpace(dto.OsVersion) ? "—" : dto.OsVersion!;
        ClientVersion = string.IsNullOrWhiteSpace(dto.ClientVersion) ? "—" : dto.ClientVersion!;
        Locale = string.IsNullOrWhiteSpace(dto.Locale) ? "—" : dto.Locale!;
        ConnectedAt = FormatDateTime(dto.ConnectedAt);
        LastActivityAt = FormatDateTime(dto.LastActivityAt);
        LastCleanupAt = FormatDateTime(dto.LastCleanupAt);
        IsActive = dto.IsActive;
        CanTerminate = canTerminate && dto.IsActive;
    }

    public string Id { get; }

    /// <summary>Это устройство, с которого открыт текущий клиент.</summary>
    public bool IsCurrent { get; }

    public bool IsActive { get; }

    /// <summary>Администратор может завершить эту активную сессию.</summary>
    public bool CanTerminate { get; }

    public string ComputerName { get; }
    public string IpAddress { get; }
    public string OsVersion { get; }
    public string ClientVersion { get; }
    public string Locale { get; }
    public string ConnectedAt { get; }
    public string LastActivityAt { get; }
    public string LastCleanupAt { get; }

    /// <summary>Заголовок строки: имя компьютера (+ «это устройство» для текущей сессии).</summary>
    public string Title => IsCurrent ? $"{ComputerName} ({Loc["profile.session.current"]})" : ComputerName;

    /// <summary>Текст активности сессии: «активна» / «завершена».</summary>
    public string StateText => IsActive ? Loc["profile.session.active"] : Loc["profile.session.inactive"];

    /// <summary>Многострочное описание сессии для отображения.</summary>
    public string Details => string.Join("  •  ", new[]
    {
        $"{Loc["profile.session.ip"]}: {IpAddress}",
        $"{Loc["profile.session.os"]}: {OsVersion}",
        $"{Loc["profile.session.client"]}: {ClientVersion}",
        $"{Loc["profile.session.locale"]}: {Locale}"
    });

    /// <summary>Временные метки сессии.</summary>
    public string Timestamps => string.Join("  •  ", new[]
    {
        $"{Loc["profile.session.connected"]}: {ConnectedAt}",
        $"{Loc["profile.session.last_activity"]}: {LastActivityAt}",
        $"{Loc["profile.session.last_cleanup"]}: {LastCleanupAt}"
    });

    /// <summary>ISO-время в локальное «dd.MM.yyyy HH:mm» (пустое значение — «—»).</summary>
    private static string FormatDateTime(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return "—";
        if (!DateTime.TryParse(iso, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
            return "—";
        return utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    }
}
