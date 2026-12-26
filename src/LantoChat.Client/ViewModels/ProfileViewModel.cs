using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LantoChat.Client.Services;
using LantoChat.Shared;

namespace LantoChat.Client.ViewModels;

/// <summary>
/// Модель представления окна «Профиль» (собственный профиль пользователя):
/// данные учётной записи, список сессий (мультилогин), сведения о клиентской очистке
/// («Последняя очистка: …», «Срок хранения: N дн.») и переключатель локального fallback-режима.
/// </summary>
public sealed partial class ProfileViewModel : ObservableObject
{
    private static LocalizationService Loc => LocalizationService.Instance;

    private readonly ApiClient _api;
    private readonly string? _currentSessionId;

    public ProfileViewModel(ApiClient api, string? currentSessionId)
    {
        _api = api;
        _currentSessionId = currentSessionId;
        // Чекбокс «Разрешить очистку при недоступности сервера» хранится в settings.json клиента.
        _allowOfflineCleanup = SettingsService.Instance.Current.ClientCleanupEnabled;
        Loc.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>Сессии пользователя (все, включая завершённые).</summary>
    public ObservableCollection<SessionItemViewModel> Sessions { get; } = new();

    [ObservableProperty]
    private string _displayName = "";

    [ObservableProperty]
    private string _username = "";

    [ObservableProperty]
    private string _roleText = "";

    [ObservableProperty]
    private string _presenceText = "";

    [ObservableProperty]
    private string _activeSessionsText = "";

    /// <summary>«Последняя очистка: 25.12.2026 03:00» или «Последняя очистка: ещё не выполнялась».</summary>
    [ObservableProperty]
    private string _lastCleanupText = "";

    /// <summary>«Срок хранения: 30 дн.».</summary>
    [ObservableProperty]
    private string _retentionText = "";

    /// <summary>Чекбокс «Разрешить очистку при недоступности сервера» (client_cleanup_enabled).</summary>
    [ObservableProperty]
    private bool _allowOfflineCleanup;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _errorText = "";

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private bool _hasSessions;

    [ObservableProperty]
    private bool _isEmptySessions;

    private UserProfileDto? _profile;

    /// <summary>Загрузить профиль с сервера (GET /api/users/me/profile).</summary>
    [RelayCommand]
    public async Task LoadAsync()
    {
        IsLoading = true;
        HasError = false;
        ErrorText = "";
        try
        {
            _profile = await _api.GetMyProfileAsync();
            ApplyProfile(_profile);
        }
        catch (ApiException ex)
        {
            HasError = true;
            ErrorText = ex.LocalizedMessage;
        }
        catch
        {
            HasError = true;
            ErrorText = Loc["profile.error"];
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Перечитать профиль по кнопке «Обновить».</summary>
    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    /// <summary>Сохранить переключатель fallback-очистки в settings.json.</summary>
    partial void OnAllowOfflineCleanupChanged(bool value)
    {
        var settings = SettingsService.Instance.Current;
        if (settings.ClientCleanupEnabled == value) return;
        settings.ClientCleanupEnabled = value;
        _ = SettingsService.Instance.SaveAsync(settings);
    }

    private void ApplyProfile(UserProfileDto profile)
    {
        var user = profile.User;
        DisplayName = string.IsNullOrEmpty(user.DisplayName) ? user.Username : user.DisplayName;
        Username = user.Username;
        RoleText = user.Role == "admin" ? Loc["profile.role.admin"] : Loc["profile.role.user"];
        PresenceText = user.Presence switch
        {
            "online" => Loc["presence.online"],
            "away" => Loc["presence.away"],
            _ => Loc["presence.offline"]
        };

        // Активные сессии — первыми, текущая сессия — первой среди активных.
        var ordered = profile.Sessions
            .OrderByDescending(s => s.IsActive)
            .ThenByDescending(s => s.Id == _currentSessionId)
            .ThenByDescending(s => s.ConnectedAt, StringComparer.Ordinal)
            .ToList();
        Sessions.Clear();
        foreach (var session in ordered) Sessions.Add(new SessionItemViewModel(session, _currentSessionId));

        var activeCount = profile.Sessions.Count(s => s.IsActive);
        ActiveSessionsText = Loc.Format("profile.active_sessions", activeCount);
        HasSessions = Sessions.Count > 0;
        IsEmptySessions = Sessions.Count == 0;

        // Сведения о клиентской очистке.
        var formatted = FormatDateTime(profile.LastCleanupAt);
        LastCleanupText = Loc.Format("profile.last_cleanup",
            formatted.Length > 0 ? formatted : Loc["profile.last_cleanup.never"]);
        var retention = profile.CleanupRetentionDays > 0
            ? profile.CleanupRetentionDays
            : SettingsService.Instance.Current.ClientCleanupRetentionDays;
        RetentionText = Loc.Format("profile.retention", retention);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        RoleText = _profile?.User.Role == "admin" ? Loc["profile.role.admin"] : Loc["profile.role.user"];
        if (_profile is not null) ApplyProfile(_profile);
    }

    private static string FormatDateTime(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return "";
        if (!DateTime.TryParse(iso, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
            return "";
        return utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Отписаться от события смены языка (вызывается при закрытии окна профиля).</summary>
    public void Detach()
    {
        Loc.LanguageChanged -= OnLanguageChanged;
    }
}
