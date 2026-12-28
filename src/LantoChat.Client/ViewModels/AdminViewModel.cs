using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LantoChat.Client.Services;
using LantoChat.Shared;

namespace LantoChat.Client.ViewModels;

/// <summary>Строка конфигурации категории клиентской очистки (чекбокс во вкладке «Клиентские профили»).</summary>
public sealed partial class CleanupCategoryItemViewModel : ObservableObject
{
    public CleanupCategoryItemViewModel(string key, bool isChecked)
    {
        Key = key;
        _isChecked = isChecked;
        _label = LocalizationService.Instance[$"admin.clients.category.{key}"];
    }

    /// <summary>Ключ категории (message_cache, emoji_history, …).</summary>
    public string Key { get; }

    /// <summary>Подпись категории (локализуется при смене языка).</summary>
    [ObservableProperty]
    private string _label = "";

    [ObservableProperty]
    private bool _isChecked;
}

/// <summary>Строка таблицы групп в админ-панели (название, участники, онлайн).</summary>
public sealed class AdminGroupRowViewModel
{
    private static LocalizationService Loc => LocalizationService.Instance;

    public AdminGroupRowViewModel(GroupDto dto)
    {
        Id = dto.Id;
        // Для системной группы Name = null — показываем локализованную подпись («Общая»/«General»).
        Name = dto.Name ?? Loc["group.general"];
        IsSystem = dto.IsSystem;
        MemberCount = dto.MemberCount;
        OnlineCount = dto.OnlineCount;
    }

    public long Id { get; }
    public string Name { get; }
    public bool IsSystem { get; }
    public int MemberCount { get; }
    public int OnlineCount { get; }
}

/// <summary>Строка таблицы пользователей в админ-панели (логин, имя, роль, присутствие).</summary>
public sealed class AdminUserRowViewModel
{
    private static LocalizationService Loc => LocalizationService.Instance;

    public AdminUserRowViewModel(UserDto dto) => User = dto;

    /// <summary>Исходный DTO пользователя (для команд редактирования).</summary>
    public UserDto User { get; }

    public long Id => User.Id;
    public string Username => User.Username;
    public string DisplayName => User.DisplayName;

    /// <summary>Локализованная роль: «Администратор» / «Пользователь».</summary>
    public string RoleText => Loc[User.Role == "admin" ? "admin.users.role_admin" : "admin.users.role_user"];

    /// <summary>Статус присутствия (online / away / offline).</summary>
    public string Presence => User.Presence ?? "offline";

    public bool IsOnline => Presence == "online";
    public bool IsAway => Presence == "away";
    public bool ShowPresenceDot => IsOnline || IsAway;
}

/// <summary>Строка таблицы сессий в админ-панели (пользователь, машина, время, статус).</summary>
public sealed class AdminSessionRowViewModel
{
    private static LocalizationService Loc => LocalizationService.Instance;

    public AdminSessionRowViewModel(SessionDto dto)
    {
        Id = dto.Id;
        User = string.IsNullOrEmpty(dto.DisplayName) ? dto.Username ?? "—" : dto.DisplayName;
        ComputerName = string.IsNullOrWhiteSpace(dto.ComputerName) ? "—" : dto.ComputerName!;
        IpAddress = string.IsNullOrWhiteSpace(dto.IpAddress) ? "—" : dto.IpAddress!;
        ClientVersion = string.IsNullOrWhiteSpace(dto.ClientVersion) ? "—" : dto.ClientVersion!;
        ConnectedAt = FormatDateTime(dto.ConnectedAt);
        LastActivityAt = FormatDateTime(dto.LastActivityAt);
        IsActive = dto.IsActive;
    }

    public string Id { get; }
    public string User { get; }
    public string ComputerName { get; }
    public string IpAddress { get; }
    public string ConnectedAt { get; }
    public string LastActivityAt { get; }
    public string ClientVersion { get; }
    public bool IsActive { get; }

    /// <summary>«активна» / «завершена» (текст на момент создания строки).</summary>
    public string Status => IsActive ? Loc["admin.sessions.active"] : Loc["admin.sessions.inactive"];

    private static string FormatDateTime(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return "—";
        if (!DateTime.TryParse(iso, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
            return "—";
        return utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    }
}

/// <summary>Строка таблицы отчётов клиентской очистки (форматированные поля для DataGrid).</summary>
public sealed class ReportRowViewModel
{
    public ReportRowViewModel(ClientCleanupReportViewDto dto)
    {
        CommandId = dto.CommandId;
        Username = dto.Username ?? "—";
        ComputerName = dto.ComputerName ?? "—";
        ExecutedAt = FormatDateTime(dto.ExecutedAt);
        FreedBytesText = AdminViewModel.FormatBytes(dto.FreedBytes);
        ErrorsText = dto.Errors.Count > 0 ? string.Join("; ", dto.Errors) : "";
    }

    public string CommandId { get; }
    public string Username { get; }
    public string ComputerName { get; }
    public string ExecutedAt { get; }
    public string FreedBytesText { get; }
    public string ErrorsText { get; }

    private static string FormatDateTime(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return "—";
        if (!DateTime.TryParse(iso, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
            return "—";
        return utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// Модель представления админ-панели: управление группами и участниками, таблица всех сессий,
/// вкладка «Серверные данные» (экспорт/импорт ZIP, автоочистка сервера, публикация обновлений)
/// и вкладка «Клиентские профили» (конфиг клиентской очистки, ручной запуск, отчёты по машинам,
/// не отчитавшиеся сессии). Данные загружаются при открытии окна (LoadAsync).
/// </summary>
public sealed partial class AdminViewModel : ObservableObject
{
    private static LocalizationService Loc => LocalizationService.Instance;

    private readonly ApiClient _api;

    /// <summary>Последние загруженные данные (для обновления текстов при смене языка).</summary>
    private ServerCleanupStatusDto? _serverStatus;
    private ClientCleanupStatusDto? _clientStatus;

    public AdminViewModel(ApiClient api)
    {
        _api = api;
        Loc.LanguageChanged += OnLanguageChanged;
    }

    // ---------- Общее ----------

    /// <summary>Сообщение о результате последнего действия.</summary>
    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private bool _hasStatus;

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Показать статус действия (и сбросить через 6 секунд не нужно — статус перезаписывается).</summary>
    private void SetStatus(string text)
    {
        StatusText = text;
        HasStatus = true;
    }

    private void SetError(System.Exception ex)
    {
        SetStatus(ex is ApiException api ? api.LocalizedMessage : Loc["admin.error"]);
    }

    // ---------- Загрузка всех данных ----------

    /// <summary>Загрузить данные всех вкладок (вызывается при открытии окна и по кнопке «Обновить»).</summary>
    [RelayCommand]
    public async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await Task.WhenAll(LoadGroupsAsync(), LoadUsersAsync(), LoadSessionsAsync(),
                LoadServerStatusAsync(), LoadClientStatusAsync(), LoadReportsAsync(), LoadRegistrationAsync(),
                LoadGeneralNotificationsAsync());
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
        catch
        {
            SetStatus(Loc["admin.error"]);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ================================================================
    // Вкладка «Группы»
    // ================================================================

    /// <summary>Все группы пользователя (системная — первая, как отдаёт сервер).</summary>
    public ObservableCollection<AdminGroupRowViewModel> Groups { get; } = new();

    [ObservableProperty]
    private AdminGroupRowViewModel? _selectedGroup;

    /// <summary>Название для создания/переименования группы.</summary>
    [ObservableProperty]
    private string _newGroupName = "";

    /// <summary>Все пользователи сервера (для добавления участников и очистки у пользователя).</summary>
    public ObservableCollection<UserDto> Users { get; } = new();

    [ObservableProperty]
    private UserDto? _selectedUserToAdd;

    /// <summary>Участники выбранной группы.</summary>
    public ObservableCollection<UserDto> GroupMembers { get; } = new();

    [ObservableProperty]
    private UserDto? _selectedMember;

    [ObservableProperty]
    private bool _hasSelectedGroup;

    partial void OnSelectedGroupChanged(AdminGroupRowViewModel? value)
    {
        HasSelectedGroup = value is not null;
        _ = LoadMembersAsync();
    }

    /// <summary>Загрузить список групп.</summary>
    public async Task LoadGroupsAsync()
    {
        var groups = (await _api.GetGroupsAsync()).Where(g => !g.IsPrivate).ToList();
        var selectedId = SelectedGroup?.Id;
        Groups.Clear();
        foreach (var group in groups) Groups.Add(new AdminGroupRowViewModel(group));
        SelectedGroup = selectedId is long id ? Groups.FirstOrDefault(g => g.Id == id) ?? (Groups.Count > 0 ? Groups[0] : null)
                                              : (Groups.Count > 0 ? Groups[0] : null);
    }

    /// <summary>Загрузить список всех пользователей (для добавления участников и вкладки «Пользователи»).</summary>
    public async Task LoadUsersAsync()
    {
        var users = await _api.GetUsersAsync();
        var selectedId = SelectedUserRow?.Id;
        Users.Clear();
        AdminUserRows.Clear();
        foreach (var user in users)
        {
            Users.Add(user);
            AdminUserRows.Add(new AdminUserRowViewModel(user));
        }
        // Восстанавливаем выбор строки (перезаполняет форму редактирования).
        SelectedUserRow = selectedId is long id ? AdminUserRows.FirstOrDefault(r => r.Id == id) : null;
    }

    /// <summary>Загрузить участников выбранной группы.</summary>
    public async Task LoadMembersAsync()
    {
        GroupMembers.Clear();
        SelectedMember = null;
        if (SelectedGroup is null) return;
        try
        {
            var members = await _api.GetGroupMembersAsync(SelectedGroup.Id);
            foreach (var member in members) GroupMembers.Add(member);
        }
        catch (ApiException)
        {
            // Группа могла быть удалена — просто оставляем список пустым.
        }
    }

    /// <summary>Создать группу с названием из NewGroupName.</summary>
    [RelayCommand]
    private async Task CreateGroupAsync()
    {
        var name = NewGroupName.Trim();
        if (name.Length == 0)
        {
            SetStatus(Loc["admin.groups.name_empty"]);
            return;
        }
        try
        {
            var group = await _api.CreateGroupAsync(name);
            NewGroupName = "";
            await LoadGroupsAsync();
            SelectedGroup = Groups.FirstOrDefault(g => g.Id == group.Id);
            SetStatus(Loc.Format("admin.groups.created", name));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    /// <summary>Переименовать выбранную группу (системную сервер не даст).</summary>
    [RelayCommand]
    private async Task RenameGroupAsync()
    {
        if (SelectedGroup is null) return;
        var name = NewGroupName.Trim();
        if (name.Length == 0)
        {
            SetStatus(Loc["admin.groups.name_empty"]);
            return;
        }
        try
        {
            await _api.RenameGroupAsync(SelectedGroup.Id, name);
            await LoadGroupsAsync();
            SetStatus(Loc.Format("admin.groups.renamed", name));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    /// <summary>Удалить выбранную группу (системную сервер не даст).</summary>
    [RelayCommand]
    private async Task DeleteGroupAsync()
    {
        if (SelectedGroup is null) return;
        var name = SelectedGroup.Name;
        try
        {
            await _api.DeleteGroupAsync(SelectedGroup.Id);
            await LoadGroupsAsync();
            SetStatus(Loc.Format("admin.groups.deleted", name));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    /// <summary>Добавить выбранного пользователя в выбранную группу.</summary>
    [RelayCommand]
    private async Task AddMemberAsync()
    {
        if (SelectedGroup is null || SelectedUserToAdd is null) return;
        try
        {
            await _api.AddGroupMemberAsync(SelectedGroup.Id, SelectedUserToAdd.Id);
            await LoadMembersAsync();
            SetStatus(Loc.Format("admin.groups.member_added", SelectedUserToAdd.DisplayName ?? SelectedUserToAdd.Username));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    /// <summary>Исключить выбранного участника из группы.</summary>
    [RelayCommand]
    private async Task RemoveMemberAsync()
    {
        if (SelectedGroup is null || SelectedMember is null) return;
        try
        {
            await _api.RemoveGroupMemberAsync(SelectedGroup.Id, SelectedMember.Id);
            await LoadMembersAsync();
            SetStatus(Loc.Format("admin.groups.member_removed", SelectedMember.DisplayName ?? SelectedMember.Username));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    // ================================================================
    // Вкладка «Пользователи»
    // ================================================================

    /// <summary>Переключатель самостоятельной регистрации (после первого администратора).</summary>
    [ObservableProperty]
    private bool _registrationEnabled = true;

    /// <summary>Системные оповещения «подключился/отключился» в общем чате (по умолчанию включены).</summary>
    [ObservableProperty]
    private bool _generalNotificationsEnabled = true;

    private bool _loadingGeneralNotifications;

    /// <summary>Идёт загрузка состояния переключателя — не применять изменение как пользовательское.</summary>
    private bool _loadingRegistration;

    /// <summary>Пользователи для таблицы вкладки (с локализованной ролью).</summary>
    public ObservableCollection<AdminUserRowViewModel> AdminUserRows { get; } = new();

    [ObservableProperty]
    private AdminUserRowViewModel? _selectedUserRow;

    [ObservableProperty]
    private bool _hasSelectedUserRow;

    // Поля общей формы: создаёт нового пользователя или сохраняет выбранного в списке.
    [ObservableProperty]
    private string _formUsername = "";

    [ObservableProperty]
    private string _formDisplayName = "";

    [ObservableProperty]
    private string _formPassword = "";

    [ObservableProperty]
    private bool _formIsAdmin;

    partial void OnSelectedUserRowChanged(AdminUserRowViewModel? value)
    {
        HasSelectedUserRow = value is not null;
        if (value is null) return;
        // Заполняем форму данными выбранного пользователя (пароль очищаем — пусто значит «не менять»).
        FormUsername = value.User.Username;
        FormDisplayName = value.User.DisplayName;
        FormPassword = "";
        FormIsAdmin = value.User.Role == "admin";
    }

    /// <summary>Загрузить состояние переключателя самостоятельной регистрации.</summary>
    public async Task LoadRegistrationAsync()
    {
        try
        {
            var status = await _api.GetAdminRegistrationAsync();
            _loadingRegistration = true;
            RegistrationEnabled = status.Enabled;
        }
        catch (ApiException)
        {
            // Переключатель не критичен — оставляем прежнее состояние.
        }
        finally
        {
            _loadingRegistration = false;
        }
    }

    /// <summary>Пользователь переключил чекбокс регистрации — сохранить на сервере.</summary>
    partial void OnRegistrationEnabledChanged(bool value)
    {
        if (_loadingRegistration) return;
        _ = ApplyRegistrationAsync(value);
    }

    private async Task ApplyRegistrationAsync(bool enabled)
    {
        try
        {
            await _api.SetAdminRegistrationAsync(enabled);
            SetStatus(Loc[enabled ? "admin.users.registration_on" : "admin.users.registration_off"]);
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
            // Откатить чекбокс к фактическому состоянию на сервере.
            await LoadRegistrationAsync();
        }
    }

    /// <summary>Загрузить состояние переключателя системных оповещений в общем чате.</summary>
    public async Task LoadGeneralNotificationsAsync()
    {
        try
        {
            var status = await _api.GetGeneralNotificationsAsync();
            _loadingGeneralNotifications = true;
            GeneralNotificationsEnabled = status.Enabled;
        }
        catch (ApiException)
        {
            // Переключатель не критичен — оставляем прежнее значение.
        }
        finally
        {
            _loadingGeneralNotifications = false;
        }
    }

    partial void OnGeneralNotificationsEnabledChanged(bool value)
    {
        if (_loadingGeneralNotifications) return;
        _ = ApplyGeneralNotificationsAsync(value);
    }

    private async Task ApplyGeneralNotificationsAsync(bool enabled)
    {
        try
        {
            await _api.SetGeneralNotificationsAsync(enabled);
            SetStatus(Loc[enabled ? "admin.users.general_notifications_on" : "admin.users.general_notifications_off"]);
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
            await LoadGeneralNotificationsAsync();
        }
    }

    /// <summary>Создать пользователя по полям формы.</summary>
    [RelayCommand]
    private async Task CreateUserAsync()
    {
        var username = FormUsername.Trim();
        if (username.Length == 0)
        {
            SetStatus(Loc["admin.users.username_empty"]);
            return;
        }
        if (FormPassword.Length < 6)
        {
            SetStatus(Loc["admin.users.password_short"]);
            return;
        }
        try
        {
            var created = await _api.CreateAdminUserAsync(new AdminCreateUserRequest
            {
                Username = username,
                DisplayName = FormDisplayName.Trim(),
                Password = FormPassword,
                Role = FormIsAdmin ? "admin" : "user"
            });
            FormUsername = "";
            FormDisplayName = "";
            FormPassword = "";
            FormIsAdmin = false;
            await LoadUsersAsync();
            SetStatus(Loc.Format("admin.users.created", created.Username));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    /// <summary>Сохранить изменения выбранного пользователя (пароль пустой — не менять).</summary>
    [RelayCommand]
    private async Task SaveUserAsync()
    {
        if (SelectedUserRow is null)
        {
            SetStatus(Loc["admin.users.select_row"]);
            return;
        }
        var username = FormUsername.Trim();
        if (username.Length == 0)
        {
            SetStatus(Loc["admin.users.username_empty"]);
            return;
        }
        try
        {
            var updated = await _api.UpdateAdminUserAsync(SelectedUserRow.Id, new AdminUpdateUserRequest
            {
                Username = username,
                DisplayName = FormDisplayName.Trim(),
                Password = FormPassword,
                Role = FormIsAdmin ? "admin" : "user"
            });
            await LoadUsersAsync();
            SetStatus(Loc.Format("admin.users.saved", updated.Username));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    /// <summary>Удалить выбранного пользователя (вызывается после подтверждения в окне админ-панели).</summary>
    public async Task DeleteSelectedUserAsync()
    {
        if (SelectedUserRow is null)
        {
            SetStatus(Loc["admin.users.select_row"]);
            return;
        }
        var target = SelectedUserRow;
        try
        {
            await _api.DeleteAdminUserAsync(target.Id);
            await LoadUsersAsync();
            await LoadMembersAsync();
            SetStatus(Loc.Format("admin.users.deleted", target.Username));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    // ================================================================
    // Вкладка «Сессии»
    // ================================================================

    /// <summary>Все сессии пользователей (активные; с включённым фильтром — и завершённые).</summary>
    public ObservableCollection<AdminSessionRowViewModel> Sessions { get; } = new();

    [ObservableProperty]
    private AdminSessionRowViewModel? _selectedSession;

    /// <summary>Показывать и завершённые сессии.</summary>
    [ObservableProperty]
    private bool _includeInactiveSessions;

    [ObservableProperty]
    private bool _hasSessions;

    [ObservableProperty]
    private bool _isEmptySessions;

    partial void OnIncludeInactiveSessionsChanged(bool value) => _ = LoadSessionsAsync();

    /// <summary>Загрузить таблицу сессий (GET /api/admin/sessions).</summary>
    public async Task LoadSessionsAsync()
    {
        var sessions = await _api.GetAdminSessionsAsync(IncludeInactiveSessions);
        Sessions.Clear();
        // Активные — первыми, свежие подключения — сверху.
        foreach (var session in sessions
                     .OrderByDescending(s => s.IsActive)
                     .ThenByDescending(s => s.ConnectedAt, StringComparer.Ordinal))
            Sessions.Add(new AdminSessionRowViewModel(session));
        HasSessions = Sessions.Count > 0;
        IsEmptySessions = Sessions.Count == 0;
    }

    /// <summary>Завершить выбранную сессию (клиент получит session_terminated).</summary>
    [RelayCommand]
    private async Task TerminateSessionAsync()
    {
        if (SelectedSession is null) return;
        try
        {
            await _api.TerminateSessionAsync(SelectedSession.Id);
            await LoadSessionsAsync();
            SetStatus(Loc.Format("admin.sessions.terminated", SelectedSession.ComputerName ?? SelectedSession.Id));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    // ================================================================
    // Вкладка «Серверные данные»
    // ================================================================

    // --- Серверная автоочистка ---

    [ObservableProperty]
    private string _serverScheduleText = "";

    [ObservableProperty]
    private string _serverRetentionText = "";

    /// <summary>Срок хранения серверных данных в днях (редактируется; 0 — ничего не удалять).</summary>
    [ObservableProperty]
    private int _serverRetentionDays = 90;

    [ObservableProperty]
    private string _serverNextRunText = "";

    [ObservableProperty]
    private string _serverLastRunText = "";

    [ObservableProperty]
    private string _serverPendingText = "";

    /// <summary>Загрузить статус серверной автоочистки.</summary>
    public async Task LoadServerStatusAsync()
    {
        _serverStatus = await _api.GetServerCleanupStatusAsync();
        ApplyServerStatus();
    }

    /// <summary>Выполнить серверную очистку немедленно.</summary>
    [RelayCommand]
    private async Task RunServerCleanupAsync()
    {
        try
        {
            var result = await _api.RunServerCleanupAsync();
            await LoadServerStatusAsync();
            SetStatus(Loc.Format("admin.server.ran", result.MessagesDeleted,
                FormatBytes(result.BytesFreed)));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    /// <summary>Сохранить срок хранения серверных данных (0 — автоочистка ничего не удаляет).</summary>
    [RelayCommand]
    private async Task SaveServerRetentionAsync()
    {
        try
        {
            var status = await _api.UpdateServerCleanupRetentionAsync(Math.Clamp(ServerRetentionDays, 0, 3650));
            _serverStatus = status;
            ApplyServerStatus();
            SetStatus(Loc.Format("admin.server.retention_saved", status.RetentionDays));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    private void ApplyServerStatus()
    {
        if (_serverStatus is null) return;
        ServerRetentionDays = _serverStatus.RetentionDays;
        ServerScheduleText = Loc.Format("admin.server.schedule", _serverStatus.Schedule, _serverStatus.RetentionDays);
        ServerNextRunText = _serverStatus.NextRunAt is null
            ? Loc["admin.server.next_run.never"]
            : Loc.Format("admin.server.next_run", FormatDateTime(_serverStatus.NextRunAt));
        ServerLastRunText = _serverStatus.LastRun is null
            ? Loc["admin.server.last_run.never"]
            : Loc.Format("admin.server.last_run", FormatDateTime(_serverStatus.LastRun.ExecutedAt),
                _serverStatus.LastRun.MessagesDeleted, FormatBytes(_serverStatus.LastRun.BytesFreed));
        ServerPendingText = Loc.Format("admin.server.pending", _serverStatus.PendingMessages, _serverStatus.PendingAttachments);
    }

    // --- Экспорт / импорт ---

    /// <summary>Скачать ZIP-архив данных сервера по указанному пути (диалог выбора файла — в code-behind).</summary>
    [RelayCommand]
    private async Task ExportAsync(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            await _api.ExportBackupAsync(path);
            SetStatus(Loc.Format("admin.server.exported", Path.GetFileName(path)));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
        catch (IOException)
        {
            SetStatus(Loc["admin.server.export_io"]);
        }
    }

    /// <summary>Импортировать ZIP-архив (подтверждение — в code-behind; данные полностью заменяются).</summary>
    [RelayCommand]
    private async Task ImportAsync(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            var result = await _api.ImportBackupAsync(path);
            SetStatus(Loc.Format("admin.server.imported", result.Files,
                result.Tables.Values.Sum()));
            // После импорта данные могут полностью измениться — перечитываем всё.
            await LoadAsync();
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
        catch (IOException)
        {
            SetStatus(Loc["admin.server.import_io"]);
        }
    }

    // --- Публикация обновления ---

    /// <summary>Путь к exe-файлу обновления (выбор файла — в code-behind).</summary>
    [ObservableProperty]
    private string _updateFilePath = "";

    [ObservableProperty]
    private string _updateVersion = "";

    [ObservableProperty]
    private string _updateMinVersion = "";

    [ObservableProperty]
    private string _updateChangelogRu = "";

    [ObservableProperty]
    private string _updateChangelogEn = "";

    /// <summary>Опубликовать обновление: multipart-загрузка файла + манифест.</summary>
    [RelayCommand]
    private async Task PublishUpdateAsync()
    {
        if (UpdateFilePath.Length == 0 || !File.Exists(UpdateFilePath))
        {
            SetStatus(Loc["admin.update.file_missing"]);
            return;
        }
        if (UpdateVersion.Trim().Length == 0)
        {
            SetStatus(Loc["admin.update.version_missing"]);
            return;
        }
        try
        {
            await _api.PublishClientUpdateAsync(UpdateFilePath, UpdateVersion.Trim(),
                UpdateMinVersion.Trim().Length > 0 ? UpdateMinVersion.Trim() : UpdateVersion.Trim(),
                UpdateChangelogRu, UpdateChangelogEn);
            SetStatus(Loc.Format("admin.update.published", UpdateVersion.Trim()));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
        catch (IOException)
        {
            SetStatus(Loc["admin.update.file_io"]);
        }
    }

    // ================================================================
    // Вкладка «Клиентские профили»
    // ================================================================

    /// <summary>Чекбоксы категорий клиентской очистки (порядок — как в CleanupCategories.All).</summary>
    public ObservableCollection<CleanupCategoryItemViewModel> CleanupCategories { get; } = new();

    [ObservableProperty]
    private bool _configEnabled = true;

    [ObservableProperty]
    private int _configRetentionDays = 30;

    [ObservableProperty]
    private string _configSchedule = "03:00";

    [ObservableProperty]
    private bool _configRunWhenConnects = true;

    /// <summary>Пользователь для кнопки «Очистить сейчас у пользователя…».</summary>
    [ObservableProperty]
    private UserDto? _selectedCleanupUser;

    [ObservableProperty]
    private string _clientNextRunText = "";

    [ObservableProperty]
    private string _clientLastCommandText = "";

    /// <summary>Отчёты о выполнении очистки (таблица по машинам).</summary>
    public ObservableCollection<ReportRowViewModel> Reports { get; } = new();

    [ObservableProperty]
    private bool _hasReports;

    [ObservableProperty]
    private bool _isEmptyReports;

    /// <summary>Сессии последней команды, которые ещё не отчитались (для кнопки «Показать не отчитавшиеся»).</summary>
    public ObservableCollection<ClientCleanupSessionStatusDto> UnreportedSessions { get; } = new();

    [ObservableProperty]
    private bool _hasUnreported;

    [ObservableProperty]
    private bool _showUnreportedOnly;

    /// <summary>Загрузить конфиг и сводку клиентской очистки.</summary>
    public async Task LoadClientStatusAsync()
    {
        _clientStatus = await _api.GetClientCleanupStatusAsync();
        var config = _clientStatus.Config;

        ConfigEnabled = config.Enabled;
        ConfigRetentionDays = config.RetentionDays;
        ConfigSchedule = config.Schedule;
        ConfigRunWhenConnects = config.RunWhenClientConnects;

        // Чекбоксы категорий: заполняем один раз, дальше только сверяем состояние.
        if (CleanupCategories.Count == 0)
        {
            foreach (var key in LantoChat.Shared.CleanupCategories.All)
                CleanupCategories.Add(new CleanupCategoryItemViewModel(key, config.Categories.Contains(key)));
        }
        else
        {
            foreach (var item in CleanupCategories)
                item.IsChecked = config.Categories.Contains(item.Key);
        }

        ApplyClientStatus();
    }

    /// <summary>Сохранить конфиг клиентской очистки (рассылается клиентам через cleanup_config_update).</summary>
    [RelayCommand]
    private async Task SaveCleanupConfigAsync()
    {
        try
        {
            var config = new ClientCleanupConfigDto
            {
                Enabled = ConfigEnabled,
                RetentionDays = Math.Clamp(ConfigRetentionDays, 1, 3650),
                Categories = CleanupCategories.Where(c => c.IsChecked).Select(c => c.Key).ToList(),
                Schedule = ConfigSchedule,
                RunWhenClientConnects = ConfigRunWhenConnects
            };
            if (config.Categories.Count == 0)
            {
                SetStatus(Loc["admin.clients.no_categories"]);
                return;
            }
            await _api.UpdateClientCleanupConfigAsync(config);
            await LoadClientStatusAsync();
            SetStatus(Loc["admin.clients.saved"]);
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    /// <summary>Очистить сейчас во всех активных сессиях.</summary>
    [RelayCommand]
    private async Task RunClientCleanupAllAsync()
    {
        try
        {
            var status = await _api.RunClientCleanupAsync();
            await LoadClientStatusAsync();
            await LoadReportsAsync();
            SetStatus(Loc.Format("admin.clients.run_sent", status.TotalSessions));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    /// <summary>Очистить сейчас у выбранного пользователя (всех его активных сессиях).</summary>
    [RelayCommand]
    private async Task RunClientCleanupUserAsync()
    {
        if (SelectedCleanupUser is null)
        {
            SetStatus(Loc["admin.clients.user_required"]);
            return;
        }
        try
        {
            var status = await _api.RunClientCleanupAsync(SelectedCleanupUser.Id);
            await LoadClientStatusAsync();
            await LoadReportsAsync();
            SetStatus(Loc.Format("admin.clients.run_user_sent",
                SelectedCleanupUser.DisplayName ?? SelectedCleanupUser.Username, status.TotalSessions));
        }
        catch (ApiException ex)
        {
            SetStatus(ex.LocalizedMessage);
        }
    }

    /// <summary>Загрузить отчёты клиентов (последние 100).</summary>
    public async Task LoadReportsAsync()
    {
        var reports = await _api.GetClientCleanupReportsAsync(limit: 100);
        Reports.Clear();
        foreach (var report in reports.OrderByDescending(r => r.ReceivedAt, StringComparer.Ordinal))
            Reports.Add(new ReportRowViewModel(report));
        HasReports = Reports.Count > 0;
        IsEmptyReports = Reports.Count == 0;
    }

    /// <summary>Перечитать отчёты по кнопке.</summary>
    [RelayCommand]
    private Task RefreshReportsAsync() => LoadReportsAsync();

    /// <summary>Показать сессии, не отчитавшиеся о последней команде очистки.</summary>
    [RelayCommand]
    private void ShowUnreported()
    {
        UnreportedSessions.Clear();
        var pending = _clientStatus?.LastCommand?.Sessions.Where(s => !s.Reported) ?? Enumerable.Empty<ClientCleanupSessionStatusDto>();
        foreach (var session in pending) UnreportedSessions.Add(session);
        HasUnreported = UnreportedSessions.Count > 0;
        ShowUnreportedOnly = true;
        SetStatus(UnreportedSessions.Count > 0
            ? Loc.Format("admin.clients.unreported_count", UnreportedSessions.Count)
            : Loc["admin.clients.unreported_empty"]);
    }

    /// <summary>Скрыть таблицу не отчитавшихся сессий.</summary>
    [RelayCommand]
    private void HideUnreported()
    {
        ShowUnreportedOnly = false;
        HasUnreported = false;
        UnreportedSessions.Clear();
    }

    private void ApplyClientStatus()
    {
        if (_clientStatus is null) return;
        ClientNextRunText = _clientStatus.NextRunAt is null
            ? Loc["admin.server.next_run.never"]
            : Loc.Format("admin.server.next_run", FormatDateTime(_clientStatus.NextRunAt));

        var last = _clientStatus.LastCommand;
        ClientLastCommandText = last is null
            ? Loc["admin.clients.no_command"]
            : Loc.Format("admin.clients.last_command", FormatDateTime(last.IssuedAt),
                last.ReportedSessions, last.TotalSessions);
    }

    // ---------- Смена языка ----------

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var category in CleanupCategories)
            category.Label = Loc[$"admin.clients.category.{category.Key}"];
        // Строки таблицы пользователей содержат локализованную роль — пересобираем их.
        var selectedId = SelectedUserRow?.Id;
        var users = Users.ToList();
        AdminUserRows.Clear();
        foreach (var user in users) AdminUserRows.Add(new AdminUserRowViewModel(user));
        SelectedUserRow = selectedId is long id ? AdminUserRows.FirstOrDefault(r => r.Id == id) : null;
        ApplyServerStatus();
        ApplyClientStatus();
    }

    /// <summary>Отписаться от события смены языка (закрытие окна).</summary>
    public void Detach() => Loc.LanguageChanged -= OnLanguageChanged;

    // ---------- Форматирование ----------

    private static string FormatDateTime(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return "";
        if (!DateTime.TryParse(iso, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
            return "";
        return utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Человекочитаемый размер: байты → КБ/МБ/ГБ.</summary>
    public static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return unit == 0 ? $"{size} {units[unit]}" : $"{size:0.##} {units[unit]}";
    }
}
