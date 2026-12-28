using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LantoChat.Client.Services;
using LantoChat.Shared;

namespace LantoChat.Client.ViewModels;

/// <summary>
/// Модель представления окна «Профиль»: собственный профиль пользователя или, при указании
/// targetUserId, профиль другого пользователя (GET /api/users/{id}/profile).
/// Показывает данные учётной записи, список сессий (мультилогин; администратор может
/// завершить активную сессию) и, для собственного профиля, сведения о клиентской очистке
/// («Последняя очистка: …», «Срок хранения: N дн.») и переключатель локального fallback-режима.
/// </summary>
public sealed partial class ProfileViewModel : ObservableObject
{
    private static LocalizationService Loc => LocalizationService.Instance;

    private readonly ApiClient _api;
    private readonly string? _currentSessionId;
    private readonly long? _targetUserId;
    private readonly bool _viewerIsAdmin;
    private readonly Action<UserDto>? _onOwnProfileUpdated;

    /// <param name="api">Клиент REST API.</param>
    /// <param name="currentSessionId">Идентификатор текущей WS-сессии (для пометки «это устройство»).</param>
    /// <param name="targetUserId">null — собственный профиль; иначе — профиль пользователя с этим id.</param>
    /// <param name="viewerIsAdmin">Текущий пользователь — администратор (может видеть и завершать сессии).</param>
    public ProfileViewModel(ApiClient api, string? currentSessionId, long? targetUserId = null,
        bool viewerIsAdmin = false, Action<UserDto>? onOwnProfileUpdated = null)
    {
        _api = api;
        _currentSessionId = currentSessionId;
        _targetUserId = targetUserId;
        _viewerIsAdmin = viewerIsAdmin;
        _onOwnProfileUpdated = onOwnProfileUpdated;

        // Чекбокс «Разрешить очистку при недоступности сервера» хранится в settings.json клиента.
        _allowOfflineCleanup = SettingsService.Instance.Current.ClientCleanupEnabled;
        Loc.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>Это собственный профиль (не чужой).</summary>
    public bool IsOwnProfile => _targetUserId is null;

    /// <summary>Сессии пользователя.</summary>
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

    /// <summary>Показывать блок сессий (в чужом профиле — только администратору).</summary>
    public bool ShowSessions => IsOwnProfile || _viewerIsAdmin;

    /// <summary>Показывать блок клиентской очистки (только в собственном профиле).</summary>
    public bool ShowCleanup => IsOwnProfile;

    /// <summary>Сообщение о результате действия (например, «Сессия завершена»).</summary>
    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private bool _hasStatus;

    /// <summary>Поля редактирования собственного профиля (логин и отображаемое имя).</summary>
    [ObservableProperty]
    private string _editUsername = "";

    [ObservableProperty]
    private string _editDisplayName = "";

    /// <summary>Показывать блок переименования себя (только в собственном профиле).</summary>
    public bool CanEditOwnProfile => IsOwnProfile;

    /// <summary>Заголовок окна: «Профиль» или «Профиль: Имя».</summary>
    [ObservableProperty]
    private string _windowTitle = "";

    private UserProfileDto? _profile;

    /// <summary>Загрузить профиль с сервера (GET /api/users/me/profile или /api/users/{id}/profile).</summary>
    [RelayCommand]
    public async Task LoadAsync()
    {
        IsLoading = true;
        HasError = false;
        ErrorText = "";
        try
        {
            _profile = _targetUserId is long userId
                ? await _api.GetUserProfileAsync(userId)
                : await _api.GetMyProfileAsync();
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

    /// <summary>Переименовать себя: сохранить новый логин и отображаемое имя.</summary>
    [RelayCommand]
    private async Task SaveOwnProfileAsync()
    {
        if (!IsOwnProfile) return;
        HasStatus = false;
        HasError = false;
        ErrorText = "";
        try
        {
            var updated = await _api.UpdateMyProfileAsync(new UpdateProfileRequest
            {
                Username = EditUsername.Trim(),
                DisplayName = EditDisplayName.Trim()
            });
            _onOwnProfileUpdated?.Invoke(updated);
            await LoadAsync();
            HasStatus = true;
            StatusText = Loc["profile.edit.saved"];
        }
        catch (ApiException ex)
        {
            HasError = true;
            ErrorText = ex.LocalizedMessage;
        }
        catch
        {
            HasError = true;
            ErrorText = Loc["profile.edit.error"];
        }
    }

    /// <summary>Завершить активную сессию пользователя (только администратор).</summary>
    [RelayCommand]
    private async Task TerminateSessionAsync(SessionItemViewModel? session)
    {
        if (session is null || !session.CanTerminate || !_viewerIsAdmin) return;
        try
        {
            await _api.TerminateSessionAsync(session.Id);
            HasStatus = true;
            StatusText = Loc.Format("profile.session.terminated", session.ComputerName);
            await LoadAsync();
        }
        catch (ApiException ex)
        {
            HasStatus = true;
            StatusText = ex.LocalizedMessage;
        }
        catch
        {
            HasStatus = true;
            StatusText = Loc["profile.terminate.error"];
        }
    }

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
        if (IsOwnProfile)
        {
            EditUsername = user.Username;
            EditDisplayName = user.DisplayName;
        }
        RoleText = user.Role == "admin" ? Loc["profile.role.admin"] : Loc["profile.role.user"];
        PresenceText = user.Presence switch
        {
            "online" => Loc["presence.online"],
            "away" => Loc["presence.away"],
            _ => Loc["presence.offline"]
        };
        WindowTitle = IsOwnProfile
            ? Loc["profile.title"]
            : Loc.Format("profile.title.other", DisplayName);

        // Активные сессии — первыми, текущая сессия — первой среди активных.
        var canTerminate = _viewerIsAdmin;
        var ordered = profile.Sessions
            .OrderByDescending(s => s.IsActive)
            .ThenByDescending(s => s.Id == _currentSessionId)
            .ThenByDescending(s => s.ConnectedAt, StringComparer.Ordinal)
            .ToList();
        Sessions.Clear();
        foreach (var session in ordered)
            Sessions.Add(new SessionItemViewModel(session, _currentSessionId, canTerminate));

        var activeCount = profile.Sessions.Count(s => s.IsActive);
        ActiveSessionsText = Loc.Format("profile.active_sessions", activeCount);
        HasSessions = Sessions.Count > 0;
        IsEmptySessions = Sessions.Count == 0;

        // Сведения о клиентской очистке (личный блок — только в своём профиле).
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
