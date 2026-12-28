using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LantoChat.Client.Models;
using LantoChat.Client.Services;
using LantoChat.Shared;

namespace LantoChat.Client.ViewModels;

/// <summary>
/// Модель представления главного окна: список чатов, лента сообщений выбранного чата,
/// отправка и приём сообщений через WebSocket, история с пагинацией, счётчики непрочитанных.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly ApiClient _api;
    private readonly WebSocketClient _ws;
    private readonly AuthState _auth;
    private readonly AttachmentService _attachments;
    private readonly SynchronizationContext? _ui;
    private readonly Dictionary<long, (string? UpdatedAt, ImageSource? Image)> _memberAvatarCache = new();

    /// <summary>Обработчик событий синхронизации состояния между сессиями пользователя.</summary>
    private readonly SessionSyncHandler _sessionSync = new();

    private static LocalizationService Loc => LocalizationService.Instance;

    /// <summary>Является ли текущее подключение основной сессией пользователя (самая ранняя активная).</summary>
    private bool _isPrimarySession = true;

    public MainViewModel(ApiClient api, WebSocketClient ws, AuthState auth)
    {
        _api = api;
        _ws = ws;
        _auth = auth;
        _attachments = new AttachmentService(api);
        _ui = SynchronizationContext.Current;

        UserDisplayName = string.IsNullOrEmpty(auth.DisplayName) ? auth.Username : auth.DisplayName;
        Messages.CollectionChanged += OnMessagesChanged;

        _ws.Connected += OnWsConnected;
        _ws.Disconnected += OnWsDisconnected;
        _ws.MessageReceived += OnWsMessage;
        _ws.SessionTerminated += OnSessionTerminated;
        Loc.LanguageChanged += OnLanguageChanged;

        // Синхронизация состояния между сессиями пользователя.
        _sessionSync.UnreadChanged += (groupId, count) => Post(() => SetUnread(groupId, count));
        _sessionSync.MessageReadSynced += OnMessageReadSynced;
        _sessionSync.GroupMembershipChanged += OnGroupMembershipChanged;
        _sessionSync.SessionsChanged += () => _ = RefreshPrimarySessionAsync();
    }

    /// <summary>
    /// Событие message_read_sync: сообщение прочитано в другой сессии пользователя.
    /// Снимаем бейдж непрочитанного у группы (точное значение придёт в unread_changed)
    /// и обновляем список чатов, чтобы счётчики совпали на всех машинах.
    /// </summary>
    private void OnMessageReadSynced(long groupId, long messageId, long userId)
    {
        Post(() =>
        {
            SetUnread(groupId, 0);
            _ = LoadGroupsAsync();
        });
    }

    /// <summary>Событие group_membership_changed: обновляем список чатов и шапку выбранного чата.</summary>
    private void OnGroupMembershipChanged(long? groupId)
    {
        _ = LoadGroupsAsync();
        var selected = SelectedGroup;
        if (selected is not null && (groupId is null || groupId == selected.Id))
            _ = LoadMembersAsync(selected.Id);
    }

    /// <summary>Чаты пользователя (системный — первым, как их отдаёт сервер).</summary>
    public ObservableCollection<GroupItemViewModel> Groups { get; } = new();

    /// <summary>Быстрые реакции для контекстного меню сообщения (правый клик).</summary>
    public static IReadOnlyList<string> QuickReactions { get; } = new[] { "👍", "❤️", "😄", "😮", "😢", "🙏" };

    /// <summary>Участники выбранного чата с индикаторами присутствия (шапка чата).</summary>
    public ObservableCollection<MemberItemViewModel> Members { get; } = new();

    /// <summary>Показывать список участников в шапке.</summary>
    public bool HasMembers => Members.Count > 0;

    private ObservableCollection<MessageItemViewModel> _messages = new();

    /// <summary>
    /// Сообщения выбранного чата. При загрузке новой страницы истории коллекция заменяется целиком:
    /// так ListBox гарантированно пересоздаёт контейнеры и не оставляет строки предыдущего чата.
    /// </summary>
    public ObservableCollection<MessageItemViewModel> Messages
    {
        get => _messages;
        private set
        {
            if (ReferenceEquals(_messages, value)) return;
            _messages.CollectionChanged -= OnMessagesChanged;
            _messages = value;
            _messages.CollectionChanged += OnMessagesChanged;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasMessages));
            OnPropertyChanged(nameof(IsEmptyChat));
        }
    }

    [ObservableProperty]
    private GroupItemViewModel? _selectedGroup;

    [ObservableProperty]
    private string _draft = "";

    [ObservableProperty]
    private bool _hasMore;

    [ObservableProperty]
    private bool _isLoadingHistory;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private string _errorMessage = "";

    [ObservableProperty]
    private string _userDisplayName = "";

    /// <summary>Пользователь вышел из учётной записи (кнопка «Выйти»).</summary>
    public event Action? LogoutRequested;

    /// <summary>Запрос открыть окно собственного профиля (обрабатывается в App.xaml.cs).</summary>
    public event Action? ProfileRequested;

    /// <summary>Запрос открыть окно настроек (обрабатывается в App.xaml.cs).</summary>
    public event Action? SettingsRequested;

    /// <summary>Запрос открыть админ-панель (обрабатывается в App.xaml.cs; только для роли admin).</summary>
    public event Action? AdminRequested;

    /// <summary>Текущий пользователь — администратор (показывать кнопку «Администрирование»).</summary>
    public bool IsAdmin => _auth.Role == "admin";

    /// <summary>Запрос открыть профиль другого пользователя по его идентификатору.</summary>
    public event Action<long>? UserProfileRequested;

    /// <summary>Запросить открытие окна профиля (кнопка «Профиль» в левой панели).</summary>
    public void RequestProfile() => ProfileRequested?.Invoke();

    /// <summary>Запросить открытие окна настроек (кнопка «Настройки» и пункт меню трея).</summary>
    public void RequestSettings() => SettingsRequested?.Invoke();

    /// <summary>Запросить открытие админ-панели (кнопка «Администрирование» в левой панели).</summary>
    public void RequestAdmin() => AdminRequested?.Invoke();

    /// <summary>Запросить открытие профиля другого пользователя (правый клик по участнику в шапке).</summary>
    public void RequestUserProfile(long userId) => UserProfileRequested?.Invoke(userId);

    /// <summary>Сессия завершена администратором.</summary>
    public event Action? TerminatedByAdmin;

    /// <summary>Нужно показать Toast-уведомление: идентификатор чата, название чата, автор, текст.</summary>
    public event Action<long, string, string, string>? NotificationRequested;

    /// <summary>Открыть чат по идентификатору (например, при клике по уведомлению).</summary>
    public void OpenGroup(long groupId)
    {
        var group = Groups.FirstOrDefault(g => g.Id == groupId);
        if (group is not null && SelectedGroup?.Id != groupId) SelectedGroup = group;
    }

    // ---------- Вычисляемые свойства для XAML ----------

    public string Title => $"{Loc["app.title"]} {MachineInfoProvider.ClientVersion} — {UserDisplayName}";

    public string ConnectionText => Loc[IsConnected ? "main.connected" : "main.disconnected"];

    public string SelectedGroupTitle => SelectedGroup?.DisplayName ?? Loc["main.select_chat"];

    public string SelectedGroupOnline => SelectedGroup is { IsPrivate: true } ? "" : SelectedGroup?.OnlineText ?? "";

    public bool HasSelectedGroup => SelectedGroup is not null;

    /// <summary>Собеседник приватного чата: несистемная группа ровно с двумя участниками.</summary>
    public MemberItemViewModel? PrivatePartner
    {
        get
        {
            if (SelectedGroup is not { IsPrivate: true } || Members.Count == 0) return null;
            return Members.FirstOrDefault(m => m.Id != _auth.UserId) ?? Members.FirstOrDefault();
        }
    }

    public bool IsPrivateChat => PrivatePartner is not null;
    public bool ShowGroupMembersPanel => HasSelectedGroup && !IsPrivateChat;
    public bool ShowPrivateProfilePanel => IsPrivateChat;
    public bool ShowNoChatPanel => !HasSelectedGroup;
    public string RightPanelTitle => IsPrivateChat ? Loc["main.right_profile"] : Loc["main.right_members"];

    public bool HasMessages => Messages.Count > 0;

    public bool IsEmptyChat => SelectedGroup is not null && Messages.Count == 0 && !IsLoadingHistory;

    public bool ShowLoadMore => HasMore && !IsLoadingHistory;

    partial void OnIsConnectedChanged(bool value) => OnPropertyChanged(nameof(ConnectionText));

    partial void OnHasMoreChanged(bool value) => OnPropertyChanged(nameof(ShowLoadMore));

    partial void OnUserDisplayNameChanged(string value) => OnPropertyChanged(nameof(Title));

    partial void OnIsLoadingHistoryChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowLoadMore));
        OnPropertyChanged(nameof(IsEmptyChat));
    }

    partial void OnSelectedGroupChanged(GroupItemViewModel? value)
    {
        OnPropertyChanged(nameof(SelectedGroupTitle));
        OnPropertyChanged(nameof(SelectedGroupOnline));
        OnPropertyChanged(nameof(HasSelectedGroup));
        OnPropertyChanged(nameof(IsEmptyChat));
        if (value is not null)
        {
            _ = LoadHistoryAsync(reset: true);
            _ = LoadMembersAsync(value.Id);
        }
        else
        {
            Members.Clear();
            OnPropertyChanged(nameof(HasMembers));
        }
        NotifyRightPanelChanged();
    }

    private void NotifyRightPanelChanged()
    {
        OnPropertyChanged(nameof(PrivatePartner));
        OnPropertyChanged(nameof(IsPrivateChat));
        OnPropertyChanged(nameof(ShowGroupMembersPanel));
        OnPropertyChanged(nameof(ShowPrivateProfilePanel));
        OnPropertyChanged(nameof(ShowNoChatPanel));
        OnPropertyChanged(nameof(RightPanelTitle));
    }

    /// <summary>Открыть приватный чат с пользователем; история берётся с сервера.</summary>
    public async Task OpenPrivateChatWithAsync(long partnerId)
    {
        await OpenPrivateChatAndSelectAsync(partnerId).ConfigureAwait(false);
    }

    /// <summary>Открыть приватный чат и дождаться, пока он станет выбранным (для отправки файлов).</summary>
    private async Task<bool> OpenPrivateChatAndSelectAsync(long partnerId)
    {
        if (partnerId == _auth.UserId) return false;
        ErrorMessage = "";
        try
        {
            var opened = await _api.OpenPrivateChatAsync(partnerId).ConfigureAwait(false);
            var groups = await _api.GetGroupsAsync().ConfigureAwait(false);
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() =>
            {
                try
                {
                    MergeGroups(groups);
                    var vm = Groups.FirstOrDefault(g => g.Id == opened.Id);
                    if (vm is null)
                    {
                        vm = new GroupItemViewModel(opened);
                        Groups.Add(vm);
                        MarkPrivateHeader();
                    }
                    SelectedGroup = vm;
                    done.TrySetResult(true);
                }
                catch
                {
                    done.TrySetResult(false);
                }
            });
            return await done.Task.ConfigureAwait(false);
        }
        catch (ApiException ex) { SetError(ex.LocalizedMessage); return false; }
        catch (Exception) { SetError(LocalizationService.TE(ErrorKeys.InternalError)); return false; }
    }

    /// <summary>Закрыть приватный чат в левом списке (история на сервере сохраняется).</summary>
    [RelayCommand]
    private async Task ClosePrivateChatAsync(GroupItemViewModel? group)
    {
        if (group is null || !group.IsPrivate) return;
        ErrorMessage = "";
        try
        {
            await _api.ClosePrivateChatAsync(group.Id).ConfigureAwait(false);
            await LoadGroupsAsync().ConfigureAwait(false);
        }
        catch (ApiException ex) { SetError(ex.LocalizedMessage); }
        catch (Exception) { SetError(LocalizationService.TE(ErrorKeys.InternalError)); }
    }

    /// <summary>Показать заголовок «Приватные чаты» только один раз — перед первым приватным чатом.</summary>
    private void MarkPrivateHeader()
    {
        var headerShown = false;
        foreach (var group in Groups)
        {
            group.ShowPrivateHeader = group.IsPrivate && !headerShown;
            if (group.IsPrivate) headerShown = true;
        }
    }

    /// <summary>Загрузить фото-аватар участника для правой панели (с простым кэшем по версии).</summary>
    private async Task LoadMemberAvatarAsync(MemberItemViewModel member)
    {
        if (!member.HasAvatarPhoto) return;
        var version = member.AvatarUpdatedAt;
        if (_memberAvatarCache.TryGetValue(member.Id, out var cached) && cached.UpdatedAt == version)
        {
            Post(() => member.SetAvatarImage(cached.Image));
            return;
        }
        try
        {
            var bytes = await _api.GetUserAvatarAsync(member.Id).ConfigureAwait(false);
            var image = AvatarImageService.ImageFromBytes(bytes);
            _memberAvatarCache[member.Id] = (version, image);
            Post(() => member.SetAvatarImage(image));
        }
        catch
        {
            // Без фото показываем эмодзи/заглушку.
        }
    }

    // ---------- Файлы извне (контекстное меню Explorer, --send) ----------

    /// <summary>Запрос на выбор получателя для файлов из контекстного меню (диалог показывает App).</summary>
    public event Action<IReadOnlyList<string>>? ExternalSendRequested;

    /// <summary>
    /// Принять файлы/папки от контекстного меню Explorer (второй экземпляр → pipe → здесь).
    /// Получатель не известен: App показывает диалог выбора чата.
    /// </summary>
    public void EnqueueExternalFiles(IReadOnlyList<string> paths)
    {
        var valid = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        if (valid.Length == 0) return;
        ExternalSendRequested?.Invoke(valid);
    }

    /// <summary>Отправить файлы/папки в выбранный в диалоге чат (чат становится текущим).</summary>
    public async Task SendFilesToGroupAsync(GroupItemViewModel group, IReadOnlyList<string> paths)
    {
        if (SelectedGroup?.Id != group.Id) SelectedGroup = group;
        await SendFilesAsync(paths).ConfigureAwait(false);
    }

    /// <summary>Текущий пользователь (для исключения себя из списка получателей).</summary>
    public long CurrentUserId => _auth.UserId;

    /// <summary>Все пользователи сервера для выбора адресата отправки файлов.</summary>
    public async Task<List<UserDto>> GetRecipientUsersAsync()
    {
        try { return await _api.GetUsersAsync().ConfigureAwait(false); }
        catch { return new List<UserDto>(); }
    }

    /// <summary>Отправить файлы выбранному получателю: в существующую группу или в приват пользователю.</summary>
    public async Task SendFilesToRecipientAsync(RecipientItemViewModel recipient, IReadOnlyList<string> paths)
    {
        if (recipient.IsUser)
        {
            // Продолжение должно вернуться в UI-поток: SendFilesAsync меняет коллекцию сообщений.
            if (!await OpenPrivateChatAndSelectAsync(recipient.Id)) return;
        }
        else
        {
            var group = Groups.FirstOrDefault(g => g.Id == recipient.Id);
            if (group is null) return;
            if (SelectedGroup?.Id != group.Id) SelectedGroup = group;
        }
        await SendFilesAsync(paths);
    }

    /// <summary>Загрузить участников чата с их присутствием (для индикаторов и тултипов в шапке).</summary>
    private async Task LoadMembersAsync(long groupId)
    {
        try
        {
            var users = await _api.GetGroupMembersAsync(groupId).ConfigureAwait(false);
            Post(() =>
            {
                if (SelectedGroup?.Id != groupId) return;
                Members.Clear();
                // Сначала в сети, затем отошедшие, затем остальные — по алфавиту.
                var ordered = users
                    .OrderBy(u => u.Presence == "online" ? 0 : u.Presence == "away" ? 1 : 2)
                    .ThenBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase);
                foreach (var user in ordered) Members.Add(new MemberItemViewModel(user));
                OnPropertyChanged(nameof(HasMembers));
                NotifyRightPanelChanged();
                foreach (var member in Members.Where(m => m.HasAvatarPhoto))
                    _ = LoadMemberAvatarAsync(member);
            });
        }
        catch
        {
            // Список участников не критичен для чата.
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasMessages));
        OnPropertyChanged(nameof(IsEmptyChat));
    }

    // ---------- Запуск ----------

    /// <summary>Запустить WebSocket-клиент и загрузить список чатов.</summary>
    public async Task StartAsync()
    {
        _ = _ws.StartAsync(_api.WebSocketUrl, _api.Token ?? "");
        await LoadGroupsAsync();
    }

    /// <summary>Загрузить список чатов и слить его с текущим (сохраняя выбранный чат).</summary>
    public async Task LoadGroupsAsync()
    {
        try
        {
            var groups = await _api.GetGroupsAsync().ConfigureAwait(false);
            Post(() =>
            {
                MergeGroups(groups);
                if (SelectedGroup is null && Groups.Count > 0)
                    SelectedGroup = Groups[0];
                NotifyUnreadState(); // бейдж в трее учитывает счётчики, пришедшие с сервера
            });
        }
        catch (ApiException ex)
        {
            SetError(ex.LocalizedMessage);
        }
        catch (Exception)
        {
            SetError(LocalizationService.TE(ErrorKeys.InternalError));
        }
    }

    private void MergeGroups(List<GroupDto> groups)
    {
        // Удаляем чаты, которых больше нет.
        foreach (var existing in Groups.Where(g => groups.All(n => n.Id != g.Id)).ToList())
            Groups.Remove(existing);

        // Обновляем существующие и добавляем новые в порядке сервера.
        for (var i = 0; i < groups.Count; i++)
        {
            var dto = groups[i];
            var vm = Groups.FirstOrDefault(g => g.Id == dto.Id);
            if (vm is null)
            {
                vm = new GroupItemViewModel(dto);
                Groups.Insert(Math.Min(i, Groups.Count), vm);
            }
            else
            {
                vm.Update(dto);
                var current = Groups.IndexOf(vm);
                if (current != i) Groups.Move(current, i);
            }
        }

        // Если выбранного чата больше нет — сбрасываем выбор.
        if (SelectedGroup is not null && Groups.All(g => g.Id != SelectedGroup.Id))
        {
            SelectedGroup = null;
            Messages.Clear();
            HasMore = false;
        }

        MarkPrivateHeader();

        // Заголовок выбранного чата связан с SelectedGroup-объектом, а не с его свойствами:
        // после обновления OnlineText уведомляем привязки заголовка.
        OnPropertyChanged(nameof(SelectedGroupTitle));
        OnPropertyChanged(nameof(SelectedGroupOnline));
    }

    // ---------- История и прочтение ----------

    /// <summary>Загрузить историю выбранного чата: reset = true — последняя страница, false — более старые.</summary>
    private async Task LoadHistoryAsync(bool reset)
    {
        var group = SelectedGroup;
        if (group is null || IsLoadingHistory) return;

        IsLoadingHistory = true;
        try
        {
            long? beforeId = reset ? null : (Messages.Count > 0 ? Messages[0].Id : (long?)null);
            var history = await _api.GetHistoryAsync(group.Id, beforeId, 50).ConfigureAwait(false);

            Post(() =>
            {
                if (SelectedGroup?.Id != group.Id) return;

                var items = history.Messages.Select(m => NewMessageItem(m)).ToList();
                if (reset)
                {
                    Messages = new ObservableCollection<MessageItemViewModel>(items);
                    HasMore = history.HasMore;
                    _ = MarkVisibleReadAsync(group.Id);
                }
                else
                {
                    for (var i = items.Count - 1; i >= 0; i--) Messages.Insert(0, items[i]);
                    HasMore = history.HasMore;
                    _ = MarkVisibleReadAsync(group.Id);
                }
            });
        }
        catch (ApiException ex)
        {
            SetError(ex.LocalizedMessage);
        }
        finally
        {
            IsLoadingHistory = false;
        }
    }

    /// <summary>Подгрузить предыдущую страницу истории (вызывается при прокрутке вверх).</summary>
    public Task LoadOlderMessagesAsync() => LoadHistoryAsync(reset: false);

    [RelayCommand]
    private Task LoadMoreAsync() => LoadOlderMessagesAsync();

    /// <summary>Отметить все видимые входящие сообщения чата прочитанными (ack read).</summary>
    private async Task MarkVisibleReadAsync(long groupId)
    {
        if (SelectedGroup?.Id != groupId) return;
        foreach (var message in Messages)
        {
            if (message.Id <= 0 || message.IsOwn || message.IsSystem) continue;
            var myReceipt = message.Dto?.Receipts?.FirstOrDefault(r => r.UserId == _auth.UserId);
            if (myReceipt is not null && myReceipt.Status == "read") continue;
            await SendAckAsync(message.Id, "read").ConfigureAwait(false);
        }
    }

    private Task SendAckAsync(long messageId, string status) =>
        _ws.SendAsync(new { type = WsMessageTypes.Ack, messageId, status });

    // ---------- Отправка ----------

    [RelayCommand]
    private async Task SendAsync()
    {
        var group = SelectedGroup;
        var text = Draft?.Trim() ?? "";
        if (group is null || text.Length == 0) return;

        if (text.Length > 8000)
        {
            SetError(LocalizationService.TE(ErrorKeys.ValidationFailed));
            return;
        }

        var clientId = Guid.NewGuid().ToString("N");
        var optimistic = NewMessageItem(new MessageDto
        {
            Id = 0,
            GroupId = group.Id,
            UserId = _auth.UserId,
            UserName = UserDisplayName,
            Kind = "text",
            Text = text,
            CreatedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            ClientMessageId = clientId
        }, pending: true);

        Messages.Add(optimistic);
        Draft = "";
        ErrorMessage = "";

        // При отсутствии соединения сообщение попадёт в очередь и уйдёт после переподключения.
        await _ws.SendAsync(new
        {
            type = WsMessageTypes.SendMessage,
            groupId = group.Id,
            text,
            clientMessageId = clientId
        }, queueIfOffline: true);
    }

    [RelayCommand]
    private void Logout() => LogoutRequested?.Invoke();

    // ---------- Вложения ----------

    /// <summary>Кнопка «Прикрепить»: выбрать один или несколько файлов и отправить их в текущий чат.</summary>
    [RelayCommand]
    private async Task AttachFilesAsync()
    {
        if (SelectedGroup is null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Title = Loc["attach.attach"]
        };
        if (dialog.ShowDialog() == true) await SendFilesAsync(dialog.FileNames).ConfigureAwait(false);
    }

    /// <summary>
    /// Отправить файлы и/или папки в текущий чат (drag&amp;drop, вставка из буфера, диалог).
    /// Для каждого пути создаётся оптимистичное сообщение с прогрессом загрузки.
    /// </summary>
    public async Task SendFilesAsync(IEnumerable<string> paths)
    {
        var group = SelectedGroup;
        if (group is null) return;

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            var isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path)) continue;

            var fileName = isDir
                ? Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) + ".zip"
                : Path.GetFileName(path);
            long size = 0;
            if (!isDir)
            {
                try { size = new FileInfo(path).Length; }
                catch { continue; }
            }

            var clientId = Guid.NewGuid().ToString("N");
            var optimistic = NewMessageItem(new MessageDto
            {
                Id = 0,
                GroupId = group.Id,
                UserId = _auth.UserId,
                UserName = UserDisplayName,
                Kind = "file",
                CreatedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                ClientMessageId = clientId,
                Attachment = new AttachmentDto { FileName = fileName, Size = size, IsDirectory = isDir }
            }, pending: true);
            if (!isDir) optimistic.SetLocalFile(path);
            optimistic.SetUploadProgress(0, size);

            Messages.Add(optimistic);
            ErrorMessage = "";

            try
            {
                var dto = await _attachments.UploadAsync(group.Id, path, null, clientId,
                    (done, total) => Post(() => optimistic.SetUploadProgress(done, total))).ConfigureAwait(false);
                Post(() =>
                {
                    optimistic.Apply(dto);
                    optimistic.ClearProgress();
                });
            }
            catch (ApiException ex)
            {
                Post(() =>
                {
                    optimistic.ClearProgress();
                    optimistic.MarkFailed();
                    ErrorMessage = ex.LocalizedMessage;
                });
            }
            catch (Exception)
            {
                Post(() =>
                {
                    optimistic.ClearProgress();
                    optimistic.MarkFailed();
                    ErrorMessage = LocalizationService.TE(ErrorKeys.InternalError);
                });
            }
        }
    }

    /// <summary>Скачать вложение сообщения в %USERPROFILE%\Downloads\LantoChat с прогрессом.</summary>
    [RelayCommand]
    private async Task DownloadAttachmentAsync(MessageItemViewModel? message)
    {
        var attachment = message?.Dto?.Attachment;
        if (message is null || attachment is null || attachment.Id <= 0) return;
        if (!message.CanDownload) return;

        message.BeginDownload();
        message.SetDownloadProgress(0, attachment.Size);
        try
        {
            var path = await _attachments.DownloadAsync(attachment,
                (done, total) => Post(() => message.SetDownloadProgress(done, total))).ConfigureAwait(false);
            Post(() =>
            {
                message.ClearProgress();
                message.SetLocalFile(path);
            });
        }
        catch (ApiException ex)
        {
            Post(() =>
            {
                message.ClearProgress();
                ErrorMessage = ex.LocalizedMessage;
            });
        }
        catch (Exception)
        {
            Post(() =>
            {
                message.ClearProgress();
                ErrorMessage = LocalizationService.TE(ErrorKeys.InternalError);
            });
        }
    }

    // ---------- Реакции ----------

    /// <summary>
    /// Переключить реакцию на сообщении (клик по пилюле, быстрая реакция или выбор в панели).
    /// Сервер вернёт reaction_changed всем участникам группы — тогда пилюли и обновятся.
    /// </summary>
    public async Task ToggleReactionAsync(MessageItemViewModel? message, string emoji)
    {
        if (message is null || !message.CanReact || string.IsNullOrEmpty(emoji)) return;
        ErrorMessage = "";
        try
        {
            await _ws.SendAsync(new { type = WsMessageTypes.ReactionToggle, messageId = message.Id, emoji })
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            SetError(LocalizationService.TE(ErrorKeys.InternalError));
        }
    }

    /// <summary>Клик по «пилюле» реакции: переключить ту же реакцию на сообщении.</summary>
    [RelayCommand]
    private Task ToggleReactionPillAsync(ReactionPillViewModel? pill)
    {
        if (pill is null) return Task.CompletedTask;
        var message = Messages.FirstOrDefault(m => m.Id == pill.MessageId);
        return ToggleReactionAsync(message, pill.Emoji);
    }

    /// <summary>
    /// Удалить сообщение (правый клик → иконка удаления): REST-запрос к серверу;
    /// всем участникам также уходит событие message_deleted, счётчики непрочитанных пересчитываются.
    /// </summary>
    public async Task DeleteMessageAsync(MessageItemViewModel? message)
    {
        if (message is null || !message.CanDelete) return;
        ErrorMessage = "";
        try
        {
            await _api.DeleteMessageAsync(message.GroupId, message.Id).ConfigureAwait(false);
            // Событие message_deleted придёт и отправителю; убираем сообщение сразу, не дожидаясь его.
            Post(() => RemoveMessage(message.Id));
        }
        catch (ApiException ex)
        {
            SetError(ex.LocalizedMessage);
        }
        catch (Exception)
        {
            SetError(LocalizationService.TE(ErrorKeys.InternalError));
        }
    }

    /// <summary>Убрать сообщение из ленты (удалено на сервере).</summary>
    private void RemoveMessage(long messageId)
    {
        var message = Messages.FirstOrDefault(m => m.Id == messageId);
        if (message is not null) Messages.Remove(message);
    }

    /// <summary>Применить новые данные собственного профиля (после переименования или смены пароля).</summary>
    public void ApplyOwnProfile(UserDto user)
    {
        _auth.Username = user.Username;
        _auth.DisplayName = user.DisplayName;
        _auth.Role = user.Role;
        _auth.IsDefaultPassword = user.IsDefaultPassword;
        UserDisplayName = string.IsNullOrEmpty(user.DisplayName) ? user.Username : user.DisplayName;
        AuthStore.Save(_auth);
        OnPropertyChanged(nameof(IsAdmin));
    }

    /// <summary>Пользователь переименовал себя — обновить автора его сообщений и участника в шапке.</summary>
    private void ApplyUserUpdated(UserDto user)
    {
        var name = string.IsNullOrEmpty(user.DisplayName) ? user.Username : user.DisplayName;
        foreach (var message in Messages.Where(m => m.UserId == user.Id))
            message.ApplyAuthorName(name);
        var member = Members.FirstOrDefault(m => m.Id == user.Id);
        member?.Apply(user);
        if (member is not null && member.HasAvatarPhoto) _ = LoadMemberAvatarAsync(member);
        if (user.Id == _auth.UserId)
        {
            // Событие user_updated не содержит служебный флаг пароля: обновляем только имя,
            // не сбрасывая IsDefaultPassword и роль, полученные от /api/auth/me или смены пароля.
            _auth.Username = user.Username;
            _auth.DisplayName = user.DisplayName;
            UserDisplayName = name;
            AuthStore.Save(_auth);
        }
        NotifyRightPanelChanged();
    }

    /// <summary>Пользователь удалён администратором — убрать его из участников и обновить списки.</summary>
    private void ApplyUserDeleted(long userId)
    {
        foreach (var message in Messages.Where(m => m.UserId == userId))
            message.MarkAuthorDeleted();
        var member = Members.FirstOrDefault(m => m.Id == userId);
        if (member is not null)
        {
            Members.Remove(member);
            OnPropertyChanged(nameof(HasMembers));
        }
        if (SelectedGroup is not null) _ = LoadMembersAsync(SelectedGroup.Id);
        _ = LoadGroupsAsync();
        NotifyRightPanelChanged();
    }

    /// <summary>
    /// Изменить текст собственного сообщения: REST-запрос к серверу.
    /// Остальные сессии и участники получат событие message_edited.
    /// </summary>
    public async Task EditMessageAsync(MessageItemViewModel? message, string text)
    {
        if (message is null || !message.CanEdit) return;
        text = text.Trim();
        if (text.Length == 0) return;
        ErrorMessage = "";
        try
        {
            var updated = await _api.EditMessageAsync(message.GroupId, message.Id, text).ConfigureAwait(false);
            Post(() => message.ApplyEdit(updated.Text, updated.EditedAt));
        }
        catch (ApiException ex)
        {
            SetError(ex.LocalizedMessage);
        }
        catch (Exception)
        {
            SetError(LocalizationService.TE(ErrorKeys.InternalError));
        }
    }

    /// <summary>Обновить текст сообщения в ленте по событию message_edited.</summary>
    private void ApplyMessageEdited(long messageId, long groupId, string? text, string? editedAt)
    {
        var message = Messages.FirstOrDefault(m => m.Id == messageId && m.GroupId == groupId);
        message?.ApplyEdit(text, editedAt);
    }

    /// <summary>Открыть локальный файл вложения системным приложением.</summary>
    [RelayCommand]
    private void OpenLocalFile(MessageItemViewModel? message)
    {
        var path = message?.LocalPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path!) { UseShellExecute = true });
        }
        catch
        {
            ErrorMessage = LocalizationService.TE(ErrorKeys.InternalError);
        }
    }

    // ---------- События WebSocket ----------

    private void OnWsConnected() => Post(() =>
    {
        IsConnected = true;
        _ = LoadGroupsAsync();
        if (SelectedGroup is not null) _ = LoadMembersAsync(SelectedGroup.Id);
        _ = RefreshPrimarySessionAsync();
        // Дослать отчёты клиентской очистки, не отправленные из-за отсутствия соединения.
        _ = LocalCleanupService.Instance.FlushPendingAsync();
    });

    /// <summary>
    /// Определить, является ли текущее подключение основной сессией пользователя:
    /// основной считается самая ранняя активная сессия (по connectedAt).
    /// Нужно для настройки «уведомлять только в основной сессии».
    /// </summary>
    private async Task RefreshPrimarySessionAsync()
    {
        try
        {
            var profile = await _api.GetMyProfileAsync().ConfigureAwait(false);
            var active = profile.Sessions
                .Where(s => s.IsActive)
                .OrderBy(s => s.ConnectedAt, StringComparer.Ordinal)
                .ToList();
            var mySessionId = _ws.SessionId;
            _isPrimarySession = active.Count == 0
                || string.IsNullOrEmpty(mySessionId)
                || active[0].Id == mySessionId;
        }
        catch
        {
            // Если сервер недоступен, считаем сессию основной.
            _isPrimarySession = true;
        }
    }

    private void OnWsDisconnected() => Post(() => IsConnected = false);

    private void OnSessionTerminated() => Post(() => TerminatedByAdmin?.Invoke());

    private void OnWsMessage(string type, JsonElement root)
    {
        try
        {
            // События синхронизации сессий (unread_changed, message_read_sync, group_membership_changed,
            // session_connected, session_disconnected) обрабатывает SessionSyncHandler.
            if (_sessionSync.TryHandle(type, root)) return;

            switch (type)
            {
                case WsMessageTypes.MessageNew:
                    if (root.TryGetProperty("message", out var messageEl))
                    {
                        var dto = messageEl.Deserialize<MessageDto>(JsonDefaults.Options);
                        if (dto is not null) Post(() => HandleMessageNew(dto));
                    }
                    break;

                case WsMessageTypes.MessageDeleted:
                    // Сообщение удалено (автором или администратором) — убираем его из ленты.
                    if (root.TryGetProperty("messageId", out var deletedIdEl))
                    {
                        var deletedId = deletedIdEl.GetInt64();
                        Post(() => RemoveMessage(deletedId));
                    }
                    break;

                case WsMessageTypes.MessageEdited:
                    // Автор изменил текст сообщения — обновляем ленту во всех сессиях участников.
                    if (root.TryGetProperty("messageId", out var editedIdEl) && root.TryGetProperty("groupId", out var editedGroupEl))
                    {
                        var editedId = editedIdEl.GetInt64();
                        var editedGroup = editedGroupEl.GetInt64();
                        var editedText = root.TryGetProperty("text", out var editedTextEl) ? editedTextEl.GetString() : null;
                        var editedAt = root.TryGetProperty("editedAt", out var editedAtEl) && editedAtEl.ValueKind == JsonValueKind.String
                            ? editedAtEl.GetString()
                            : null;
                        Post(() => ApplyMessageEdited(editedId, editedGroup, editedText, editedAt));
                    }
                    break;

                case WsMessageTypes.PresenceChanged:
                    if (root.TryGetProperty("userId", out var pUidEl) && root.TryGetProperty("presence", out var pEl))
                    {
                        var pUid = pUidEl.GetInt64();
                        var presence = pEl.GetString() ?? "offline";
                        var lastSeen = root.TryGetProperty("lastSeenAt", out var lsEl) && lsEl.ValueKind == JsonValueKind.String
                            ? lsEl.GetString()
                            : null;
                        Post(() => ApplyPresenceChanged(pUid, presence, lastSeen));
                        // Счётчики «онлайн: N/M» в списке чатов пересчитываются на сервере.
                        _ = LoadGroupsAsync();
                        // Если пользователь не в списке участников (например, только что зарегистрировался) — обновить состав.
                        if (Members.All(m => m.Id != pUid) && SelectedGroup is not null)
                            _ = LoadMembersAsync(SelectedGroup.Id);
                    }
                    break;

                case WsMessageTypes.UserUpdated:
                    if (root.TryGetProperty("user", out var updatedUserEl))
                    {
                        var updatedUser = updatedUserEl.Deserialize<UserDto>(JsonDefaults.Options);
                        if (updatedUser is not null) Post(() => ApplyUserUpdated(updatedUser));
                    }
                    break;

                case WsMessageTypes.UserDeleted:
                    if (root.TryGetProperty("userId", out var deletedUserEl))
                    {
                        var deletedUserId = deletedUserEl.GetInt64();
                        Post(() => ApplyUserDeleted(deletedUserId));
                    }
                    break;

                case WsMessageTypes.MessageStatusChanged:
                    if (root.TryGetProperty("messageId", out var midEl) && root.TryGetProperty("status", out var stEl))
                    {
                        var mid = midEl.GetInt64();
                        var status = stEl.GetString();
                        // Полный список статусов получателей — для тултипа «доставлено N/M, прочитано K/M».
                        List<ReceiptDto>? receipts = null;
                        if (root.TryGetProperty("receipts", out var rcEl) && rcEl.ValueKind == JsonValueKind.Array)
                            receipts = rcEl.Deserialize<List<ReceiptDto>>(JsonDefaults.Options);
                        Post(() => ApplyStatus(mid, status, receipts));
                    }
                    break;

                case WsMessageTypes.ReactionChanged:
                    if (root.TryGetProperty("messageId", out var ridEl) && root.TryGetProperty("reactions", out var reactionsEl))
                    {
                        var rid = ridEl.GetInt64();
                        var groups = reactionsEl.Deserialize<List<ReactionGroupDto>>(JsonDefaults.Options);
                        if (groups is not null) Post(() => ApplyReactions(rid, groups));
                    }
                    break;

                case WsMessageTypes.CleanupCommand:
                    // Серверная команда на очистку клиентских данных (идемпотентно по command_id).
                    if (root.Deserialize<CleanupCommandDto>(JsonDefaults.Options) is { } cleanupCmd)
                        _ = LocalCleanupService.Instance.HandleCommandAsync(cleanupCmd);
                    break;

                case WsMessageTypes.CleanupConfigUpdate:
                    // Конфигурация клиентской очистки — кэшируется для локального fallback-расписания.
                    if (root.Deserialize<CleanupConfigUpdateDto>(JsonDefaults.Options) is { } cleanupCfg)
                        _ = LocalCleanupService.Instance.UpdateConfigAsync(cleanupCfg);
                    break;

                case WsMessageTypes.Error:
                    if (root.TryGetProperty("error", out var errEl))
                    {
                        var key = errEl.GetString();
                        var clientId = root.TryGetProperty("clientMessageId", out var cidEl) ? cidEl.GetString() : null;
                        Post(() => HandleWsError(key, clientId));
                    }
                    break;
            }
        }
        catch (JsonException)
        {
            // Некорректное сообщение сервера игнорируем.
        }
    }

    private void HandleMessageNew(MessageDto dto)
    {
        if (dto.Kind == "system")
        {
            if (SelectedGroup?.Id == dto.GroupId) AppendMessage(dto);
            return;
        }

        var isOwn = dto.UserId == _auth.UserId;
        if (isOwn)
        {
            // Подтверждение оптимистичного сообщения: ищем по clientMessageId.
            var pending = Messages.FirstOrDefault(m => m.ClientMessageId == dto.ClientMessageId && m.IsPending);
            if (pending is not null && SelectedGroup?.Id == dto.GroupId)
            {
                pending.Apply(dto);
                return;
            }
            if (SelectedGroup?.Id == dto.GroupId) AppendMessage(dto);
            return;
        }

        if (SelectedGroup?.Id == dto.GroupId)
        {
            AppendMessage(dto);
            _ = SendAckAsync(dto.Id, "read");
            // Чат открыт, но окно может быть свёрнуто или неактивно — тогда показываем уведомление.
            if (!IsWindowActive()) NotifyNewMessage(dto);
        }
        else
        {
            var group = Groups.FirstOrDefault(g => g.Id == dto.GroupId);
            if (group is not null) group.UnreadCount++;
            NotifyUnreadState();
            _ = SendAckAsync(dto.Id, "delivered");
            NotifyNewMessage(dto);
        }
    }

    /// <summary>Активно ли главное окно приложения (пользователь видит ленту прямо сейчас).</summary>
    private static bool IsWindowActive()
    {
        var window = System.Windows.Application.Current?.MainWindow;
        return window is not null && window.IsActive && window.WindowState != System.Windows.WindowState.Minimized;
    }

    /// <summary>Показать Toast-уведомление о новом входящем сообщении с учётом настроек клиента.</summary>
    private void NotifyNewMessage(MessageDto dto)
    {
        var settings = SettingsService.Instance.Current;
        if (!settings.NotificationsEnabled) return;
        if (settings.NotificationsOnlyPrimarySession && !_isPrimarySession) return;

        var group = Groups.FirstOrDefault(g => g.Id == dto.GroupId);
        var title = group?.DisplayName ?? Loc["app.title"];
        var author = string.IsNullOrEmpty(dto.UserName) ? Loc["toast.unknown_user"] : dto.UserName;
        var body = dto.Kind == "file"
            ? string.Format(Loc["toast.file"], dto.Attachment?.FileName ?? "")
            : (dto.Text ?? "");
        if (body.Length > 200) body = body[..200] + "…";

        NotificationRequested?.Invoke(dto.GroupId, title, author, body);
    }

    /// <summary>Создать элемент ленты с учётом роли текущего пользователя (для удаления сообщений).</summary>
    private MessageItemViewModel NewMessageItem(MessageDto dto, bool pending = false) =>
        new(dto, _auth.UserId, pending, _auth.Role == "admin");

    private void AppendMessage(MessageDto dto)
    {
        var existing = dto.Id > 0 ? Messages.FirstOrDefault(m => m.Id == dto.Id) : null;
        if (existing is not null)
        {
            existing.Apply(dto);
            return;
        }
        Messages.Add(NewMessageItem(dto));
    }

    private void SetUnread(long groupId, int count)
    {
        var group = Groups.FirstOrDefault(g => g.Id == groupId);
        if (group is not null) group.UnreadCount = count;
        NotifyUnreadState();
    }

    /// <summary>Изменилось ли наличие непрочитанных сообщений (для иконки в трее).</summary>
    public event Action<bool>? UnreadStateChanged;

    /// <summary>Последнее переданное в трей состояние непрочитанных (чтобы не дёргать без изменений).</summary>
    private bool _trayUnread;

    /// <summary>
    /// Пересчитать «есть ли хоть одно непрочитанное сообщение» и уведомить трей
    /// (в трее отображается красный бейдж на иконке при наличии непрочитанных).
    /// </summary>
    private void NotifyUnreadState()
    {
        var hasUnread = Groups.Any(g => g.UnreadCount > 0);
        if (hasUnread == _trayUnread) return;
        _trayUnread = hasUnread;
        UnreadStateChanged?.Invoke(hasUnread);
    }

    private void ApplyStatus(long messageId, string? status, List<ReceiptDto>? receipts = null)
    {
        var message = Messages.FirstOrDefault(m => m.Id == messageId);
        message?.ApplyStatus(status, receipts);
    }

    /// <summary>Обновить присутствие участника в шапке по событию presence_changed.</summary>
    private void ApplyPresenceChanged(long userId, string presence, string? lastSeenAt)
    {
        var member = Members.FirstOrDefault(m => m.Id == userId);
        member?.ApplyPresence(presence, lastSeenAt);
    }

    /// <summary>Обновить пилюли реакций сообщения по событию reaction_changed.</summary>
    private void ApplyReactions(long messageId, List<ReactionGroupDto> reactions)
    {
        var message = Messages.FirstOrDefault(m => m.Id == messageId);
        message?.ApplyReactions(reactions);
    }

    private void HandleWsError(string? errorKey, string? clientMessageId)
    {
        if (!string.IsNullOrEmpty(clientMessageId))
        {
            var pending = Messages.FirstOrDefault(m => m.ClientMessageId == clientMessageId);
            pending?.MarkFailed();
        }
        if (!string.IsNullOrEmpty(errorKey)) ErrorMessage = LocalizationService.TE(errorKey);
    }

    // ---------- Смена языка ----------

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Post(() =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(ConnectionText));
            OnPropertyChanged(nameof(SelectedGroupTitle));
            OnPropertyChanged(nameof(SelectedGroupOnline));
            foreach (var group in Groups) group.RefreshLocalization();
            foreach (var message in Messages) message.RefreshLocalization();
            foreach (var member in Members) member.RefreshLocalization();
            NotifyRightPanelChanged();
        });
    }

    // ---------- Вспомогательное ----------

    private void Post(Action action)
    {
        if (_ui is null)
        {
            action();
            return;
        }
        _ui.Post(_ =>
        {
            try { action(); }
            catch { /* ошибка в обработчике не должна ронять приложение */ }
        }, null);
    }

    private void SetError(string message) => Post(() => ErrorMessage = message);
}
