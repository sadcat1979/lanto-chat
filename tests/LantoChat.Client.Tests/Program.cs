using System.IO;
using System.Net.Http;
using System.Text.Json;
using LantoChat.Client.Services;
using LantoChat.Client.ViewModels;
using LantoChat.Shared;

// Интеграционная проверка клиентского сетевого слоя против запущенного сервера LantoChat:
// регистрация через ApiClient, подключение WebSocketClient, handshake hello, отправка и приём
// сообщений, статусы, история. Запуск: LantoChat.Client.Tests.exe [http://localhost:7800]

var baseUrl = args.Length > 0 ? args[0] : "http://localhost:7800";
var failures = 0;

void Check(string label, bool ok, string? detail = null)
{
    Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {label}{(detail is null ? "" : " :: " + detail)}");
    if (!ok) failures++;
}

async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 10000)
{
    var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
    while (DateTime.UtcNow < deadline)
    {
        if (condition()) return true;
        await Task.Delay(50);
    }
    return condition();
}

using var apiA = new ApiClient();
using var apiU = new ApiClient();
apiA.SetServer(baseUrl);
apiU.SetServer(baseUrl);

// 1. Чистая БД: сервер сам создаёт LanChatAdmin с временным паролем, регистрация по умолчанию закрыта
var suffix = DateTime.UtcNow.Ticks % 1_000_000;
Check("1. self-registration disabled by default", !(await apiA.GetRegistrationStatusAsync()).Enabled);

var publicRegistrationRejected = false;
try
{
    await apiU.RegisterAsync(new RegisterRequest
    {
        Username = $"user{suffix}", DisplayName = "User Test", Password = "secret123"
    });
}
catch (ApiException ex) { publicRegistrationRejected = ex.ErrorKey == ErrorKeys.RegistrationDisabled; }
Check("1. public registration rejected while disabled", publicRegistrationRejected);

var unknownLoginRejected = false;
try
{
    await apiA.LoginAsync(new LoginRequest { Username = $"missing{suffix}", Password = "x" });
}
catch (ApiException ex) { unknownLoginRejected = ex.ErrorKey == ErrorKeys.UserNotFound; }
Check("1. login reports unknown user", unknownLoginRejected);

var wrongPasswordRejected = false;
try
{
    await apiA.LoginAsync(new LoginRequest
    {
        Username = DefaultAdminCredentials.Username, Password = "wrong-password"
    });
}
catch (ApiException ex) { wrongPasswordRejected = ex.ErrorKey == ErrorKeys.InvalidPassword; }
Check("1. login reports wrong password", wrongPasswordRejected);

var regA = await apiA.LoginAsync(new LoginRequest
{
    Username = DefaultAdminCredentials.Username, Password = DefaultAdminCredentials.Password
});
apiA.Token = regA.Token;
Check("1. default admin created (LanChatAdmin, role=admin)",
    regA.User.Id > 0 && regA.User.Username == DefaultAdminCredentials.Username && regA.User.Role == "admin");
Check("1. default password detected for admin", regA.User.IsDefaultPassword);

// Смена временного пароля: текущий токен остаётся, остальные токены отзываются.
using var apiAdminOther = new ApiClient();
apiAdminOther.SetServer(baseUrl);
var otherAdminLogin = await apiAdminOther.LoginAsync(new LoginRequest
{
    Username = DefaultAdminCredentials.Username, Password = DefaultAdminCredentials.Password
});
apiAdminOther.Token = otherAdminLogin.Token;

var newAdminPassword = "AdminNewPass123!";
var changedAdmin = await apiA.ChangePasswordAsync(new ChangePasswordRequest
{
    CurrentPassword = DefaultAdminCredentials.Password, NewPassword = newAdminPassword
});
Check("1. admin changes default password", !changedAdmin.IsDefaultPassword);
Check("1. current admin token kept after password change", (await apiA.GetMeAsync()).Username == DefaultAdminCredentials.Username);

var otherAdminTokenRevoked = false;
try { await apiAdminOther.GetMeAsync(); }
catch (ApiException ex) { otherAdminTokenRevoked = ex.StatusCode == 401; }
Check("1. other admin token revoked after self password change", otherAdminTokenRevoked);

var defaultPasswordRejected = false;
try
{
    await apiA.LoginAsync(new LoginRequest
    {
        Username = DefaultAdminCredentials.Username, Password = DefaultAdminCredentials.Password
    });
}
catch (ApiException ex) { defaultPasswordRejected = ex.ErrorKey == ErrorKeys.InvalidPassword; }
Check("1. old default password no longer logs in", defaultPasswordRejected);

var loginAdminNew = await apiA.LoginAsync(new LoginRequest
{
    Username = DefaultAdminCredentials.Username, Password = newAdminPassword
});
Check("1. login with new admin password works", loginAdminNew.Token.Length > 20 && !loginAdminNew.User.IsDefaultPassword);

var samePasswordRejected = false;
try
{
    await apiA.ChangePasswordAsync(new ChangePasswordRequest
    {
        CurrentPassword = newAdminPassword, NewPassword = newAdminPassword
    });
}
catch (ApiException ex) { samePasswordRejected = ex.ErrorKey == ErrorKeys.PasswordSame; }
Check("1. same password rejected", samePasswordRejected);

var defaultAsNewRejected = false;
try
{
    await apiA.ChangePasswordAsync(new ChangePasswordRequest
    {
        CurrentPassword = newAdminPassword, NewPassword = DefaultAdminCredentials.Password
    });
}
catch (ApiException ex) { defaultAsNewRejected = ex.ErrorKey == ErrorKeys.PasswordDefaultForbidden; }
Check("1. default password cannot be set again", defaultAsNewRejected);

// Админ включает регистрацию, чтобы создать обычного пользователя; после этого снова выключает.
await apiA.SetAdminRegistrationAsync(true);
var regU = await apiU.RegisterAsync(new RegisterRequest { Username = $"user{suffix}", DisplayName = "User Test", Password = "secret123" });
apiU.Token = regU.Token;
Check("1. register user", regU.User.Role == "user", regU.User.Role);
await apiA.SetAdminRegistrationAsync(false);

// 1b. Любой залогиненный пользователь может переименовать себя (логин и отображаемое имя)
var originalUsername = regU.User.Username;
var renamedUsername = $"renamed{suffix}";
var renamed = await apiU.UpdateMyProfileAsync(new UpdateProfileRequest
{
    Username = renamedUsername, DisplayName = "Renamed User"
});
Check("1b. user renames self", renamed.Username == renamedUsername && renamed.DisplayName == "Renamed User");
Check("1b. token remains valid after self rename", (await apiU.GetMeAsync()).Username == renamedUsername);
regU.User.Username = renamed.Username;
regU.User.DisplayName = renamed.DisplayName;

var oldUsernameRejected = false;
try
{
    await apiU.LoginAsync(new LoginRequest { Username = originalUsername, Password = "secret123" });
}
catch (ApiException ex) { oldUsernameRejected = ex.ErrorKey == ErrorKeys.UserNotFound; }
Check("1b. login with old self-renamed username reports user not found", oldUsernameRejected);

// 1c. Необязательные телефоны и аватар (эмодзи / фото)
var withContacts = await apiU.UpdateMyProfileAsync(new UpdateProfileRequest
{
    Username = regU.User.Username,
    DisplayName = regU.User.DisplayName,
    MobilePhone = "+7 999 000-00-01",
    WorkPhone = "+7 495 000-00-02"
});
Check("1c. optional mobile/work phones saved",
    withContacts.MobilePhone == "+7 999 000-00-01" && withContacts.WorkPhone == "+7 495 000-00-02");
var profileWithPhones = await apiU.GetMyProfileAsync();
Check("1c. phones returned in profile",
    profileWithPhones.User.MobilePhone == withContacts.MobilePhone && profileWithPhones.User.WorkPhone == withContacts.WorkPhone);

var emojiAvatar = await apiU.SetAvatarEmojiAsync("😎");
Check("1c. emoji avatar set", emojiAvatar.AvatarEmoji == "😎" && !emojiAvatar.HasAvatarPhoto);
var onePixelPng = Convert.FromBase64String(
    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
var photoAvatar = await apiU.SetAvatarPhotoAsync(Convert.ToBase64String(onePixelPng), "image/png");
Check("1c. photo avatar set and replaces emoji", photoAvatar.HasAvatarPhoto && string.IsNullOrEmpty(photoAvatar.AvatarEmoji));
var downloadedAvatar = await apiA.GetUserAvatarAsync(regU.User.Id);
Check("1c. avatar photo downloadable", downloadedAvatar.SequenceEqual(onePixelPng));
var clearedAvatar = await apiU.DeleteAvatarAsync();
Check("1c. avatar cleared", !clearedAvatar.HasAvatarPhoto && string.IsNullOrEmpty(clearedAvatar.AvatarEmoji));

// 2. REST: me, users, groups, history
var me = await apiA.GetMeAsync();
Check("2. GET me", me.Username == regA.User.Username);
var users = await apiA.GetUsersAsync();
Check("2. GET users", users.Count >= 2, users.Count.ToString());
var groups = await apiA.GetGroupsAsync();
var general = groups.FirstOrDefault(g => g.IsSystem);
Check("2. general group first and localized key", groups.Count > 0 && groups[0].IsSystem && general?.SystemKey == "general", groups.FirstOrDefault()?.SystemKey ?? "none");

var history0 = await apiA.GetHistoryAsync(general!.Id, null, 50);
Check("2. GET history", history0.Messages is not null);

// 3. WebSocket: подключение и handshake
var wsA = new WebSocketClient();
var wsU = new WebSocketClient();
var connectedA = false;
var connectedU = false;
var messageNewForU = new TaskCompletionSource<MessageDto>(TaskCreationOptions.RunContinuationsAsynchronously);
var messageEditedForU = new TaskCompletionSource<(long MessageId, long GroupId, string? Text, string? EditedAt)>(TaskCreationOptions.RunContinuationsAsynchronously);
var userConnectedForA = new TaskCompletionSource<MessageDto>(TaskCreationOptions.RunContinuationsAsynchronously);
var userDisconnectedForA = new TaskCompletionSource<MessageDto>(TaskCreationOptions.RunContinuationsAsynchronously);
var generalMembershipForA = new TaskCompletionSource<(long GroupId, string? Action, long? UserId)>(TaskCreationOptions.RunContinuationsAsynchronously);
var userDeletedForA = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
var statusChangedForA = new TaskCompletionSource<(long MessageId, string? Status)>(TaskCreationOptions.RunContinuationsAsynchronously);
var errorForA = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

wsA.Connected += () => connectedA = true;
wsU.Connected += () => connectedU = true;
var fileMessageForU = new TaskCompletionSource<MessageDto>(TaskCreationOptions.RunContinuationsAsynchronously);
wsU.MessageReceived += (type, root) =>
{
    if (type == WsMessageTypes.MessageEdited)
    {
        messageEditedForU.TrySetResult((
            root.GetProperty("messageId").GetInt64(),
            root.GetProperty("groupId").GetInt64(),
            root.TryGetProperty("text", out var textEl) ? textEl.GetString() : null,
            root.TryGetProperty("editedAt", out var editedEl) ? editedEl.GetString() : null));
        return;
    }
    if (type != WsMessageTypes.MessageNew) return;
    var dto = root.GetProperty("message").Deserialize<MessageDto>(JsonDefaults.Options);
    if (dto is not null && dto.Text == "Привет из теста клиента") messageNewForU.TrySetResult(dto);
    if (dto is not null && dto.Kind == "file") fileMessageForU.TrySetResult(dto);
};
wsA.MessageReceived += (type, root) =>
{
    if (type == WsMessageTypes.MessageNew)
    {
        var dto = root.GetProperty("message").Deserialize<MessageDto>(JsonDefaults.Options);
        if (dto?.Kind == "system" && dto.UserId == regU.User.Id)
        {
            if (dto.SystemEvent == SystemEvents.UserConnected) userConnectedForA.TrySetResult(dto);
            if (dto.SystemEvent == SystemEvents.UserDisconnected) userDisconnectedForA.TrySetResult(dto);
        }
    }
    if (type == WsMessageTypes.GroupMembershipChanged)
    {
        generalMembershipForA.TrySetResult((
            root.GetProperty("groupId").GetInt64(),
            root.TryGetProperty("action", out var actionEl) ? actionEl.GetString() : null,
            root.TryGetProperty("userId", out var uidEl) && uidEl.ValueKind == JsonValueKind.Number ? uidEl.GetInt64() : null));
    }
    if (type == WsMessageTypes.UserDeleted && root.TryGetProperty("userId", out var deletedEl))
    {
        userDeletedForA.TrySetResult(deletedEl.GetInt64());
    }
    if (type == WsMessageTypes.MessageStatusChanged)
    {
        statusChangedForA.TrySetResult((root.GetProperty("messageId").GetInt64(), root.GetProperty("status").GetString()));
    }
    if (type == WsMessageTypes.Error)
    {
        errorForA.TrySetResult(root.TryGetProperty("error", out var e) ? e.GetString() ?? "" : "");
    }
};

await wsA.StartAsync(apiA.WebSocketUrl, apiA.Token!);
await wsU.StartAsync(apiU.WebSocketUrl, apiU.Token!);
Check("3. ws admin connected", await WaitUntilAsync(() => connectedA), apiA.WebSocketUrl);
Check("3. ws user connected", await WaitUntilAsync(() => connectedU));
Check("3. welcome sessionId received", await WaitUntilAsync(() => !string.IsNullOrEmpty(wsA.SessionId) && !string.IsNullOrEmpty(wsU.SessionId)));
var connectedNotice = await Task.WhenAny(userConnectedForA.Task, Task.Delay(5000)) == userConnectedForA.Task
    ? userConnectedForA.Task.Result
    : null;
Check("3. general chat notified user connected",
    connectedNotice is not null && connectedNotice.Kind == "system"
    && connectedNotice.SystemEvent == SystemEvents.UserConnected && connectedNotice.UserId == regU.User.Id);

// Участники группы должны приходить с реальным presence, а счётчик онлайн — обновляться.
var membersWithPresence = await apiA.GetGroupMembersAsync(general.Id);
Check("3. group members include online presence",
    membersWithPresence.Where(u => u.Id == regA.User.Id || u.Id == regU.User.Id).All(u => u.Presence == "online"),
    string.Join(", ", membersWithPresence.Select(u => $"{u.Username}={u.Presence}")));
var generalAfterConnect = (await apiA.GetGroupsAsync()).First(g => g.Id == general.Id);
Check("3. general group online count is current", generalAfterConnect.OnlineCount >= 2,
    $"online={generalAfterConnect.OnlineCount}/{generalAfterConnect.MemberCount}");

// 4. Отправка текста от admin: user1 получает message_new с clientMessageId
var clientId = Guid.NewGuid().ToString("N");
await wsA.SendAsync(new { type = WsMessageTypes.SendMessage, groupId = general.Id, text = "Привет из теста клиента", clientMessageId = clientId });
var received = await Task.WhenAny(messageNewForU.Task, Task.Delay(5000)) == messageNewForU.Task ? messageNewForU.Task.Result : null;
Check("4. message_new delivered to user", received is not null && received.Text == "Привет из теста клиента", received?.Text ?? "timeout");

// 5. Ack read от user1 → admin получает message_status_changed read
if (received is not null)
{
    await wsU.SendAsync(new { type = WsMessageTypes.Ack, messageId = received.Id, status = "read" });
    var changed = await Task.WhenAny(statusChangedForA.Task, Task.Delay(5000)) == statusChangedForA.Task ? statusChangedForA.Task.Result : default;
    Check("5. status changed to read", changed.Status == "read" && changed.MessageId == received.Id, $"{changed.Status}");
}

// 6. История содержит отправленное сообщение со статусом read
var history1 = await apiA.GetHistoryAsync(general.Id, null, 50);
var last = history1.Messages.LastOrDefault(m => m.Id == received?.Id);
Check("6. history has message with read status", last is not null && last.Status == "read", last?.Status ?? "missing");

// 7. Ошибка отправки (несуществующая группа) → error с clientMessageId
var badClientId = Guid.NewGuid().ToString("N");
await wsA.SendAsync(new { type = WsMessageTypes.SendMessage, groupId = 999999, text = "x", clientMessageId = badClientId });
var err = await Task.WhenAny(errorForA.Task, Task.Delay(5000)) == errorForA.Task ? errorForA.Task.Result : null;
Check("7. error for unknown group", err == ErrorKeys.GroupNotFound, err ?? "timeout");

// 8. Автопереподключение: останавливаем WS, ждём Disconnected, запускаем снова
var disconnected = false;
wsA.Disconnected += () => disconnected = true;
await wsA.StopAsync();
Check("8. disconnected event", await WaitUntilAsync(() => disconnected, 3000));
var reconnected = false;
wsA.Connected += () => reconnected = true;
await wsA.StartAsync(apiA.WebSocketUrl, apiA.Token!);
Check("8. reconnect", await WaitUntilAsync(() => reconnected, 10000));

// 9. Вложения: загрузка файла чанками, message_new получателю, скачивание с проверкой SHA-256
var attA = new AttachmentService(apiA);
var attU = new AttachmentService(apiU);
var tmpDir = Path.Combine(Path.GetTempPath(), "lanto_att_test");
Directory.CreateDirectory(tmpDir);
var filePath = Path.Combine(tmpDir, "test-file.bin");
var payload = new byte[1_200_000];
new Random(42).NextBytes(payload);
await File.WriteAllBytesAsync(filePath, payload);

var uploadProgressSeen = 0L;
var uploaded = await attA.UploadAsync(general.Id, filePath, "подпись к файлу", "att-client-1",
    (done, total) => { uploadProgressSeen = done; });
Check("9. upload file (3 chunks) -> message kind=file", uploaded.Kind == "file" && uploaded.Attachment?.Id > 0,
    $"attId={uploaded.Attachment?.Id} text={uploaded.Text}");
Check("9. upload progress reached size", uploadProgressSeen == payload.Length, uploadProgressSeen.ToString());

var fileMsg = await Task.WhenAny(fileMessageForU.Task, Task.Delay(8000)) == fileMessageForU.Task ? fileMessageForU.Task.Result : null;
Check("9. file message_new delivered to user", fileMsg?.Attachment?.FileName == "test-file.bin" && fileMsg.Attachment.Size == payload.Length,
    fileMsg?.Attachment?.FileName ?? "timeout");

var downloaded = await attU.DownloadAsync(fileMsg!.Attachment!);
var shaOrig = await ApiClient.ComputeSha256Async(filePath);
var shaDown = await ApiClient.ComputeSha256Async(downloaded);
Check("9. download to Downloads\\LantoChat with valid SHA-256",
    downloaded.StartsWith(ClientPaths.Downloads, StringComparison.OrdinalIgnoreCase) && shaOrig == shaDown, downloaded);
File.Delete(downloaded);

// 10. Докачка скачивания: .part с первыми 100000 байт -> Range-запрос -> итог совпадает
var partPath = Path.Combine(tmpDir, "resume.bin.part");
await File.WriteAllBytesAsync(partPath, payload.Take(100_000).ToArray());
await apiU.DownloadAttachmentAsync(fileMsg.Attachment!.Id, partPath, payload.Length, shaOrig);
var shaResumed = await ApiClient.ComputeSha256Async(partPath);
Check("10. resume download via Range", shaResumed == shaOrig);
File.Delete(partPath);

// 11. Папка упаковывается в zip и отправляется с признаком IsDirectory
var folderPath = Path.Combine(tmpDir, "mydir");
Directory.CreateDirectory(folderPath);
await File.WriteAllTextAsync(Path.Combine(folderPath, "a.txt"), "hello folder");
var folderMsg = await attA.UploadAsync(general.Id, folderPath, null, "att-client-2");
Check("11. upload folder as zip", folderMsg.Attachment?.FileName == "mydir.zip" && folderMsg.Attachment.IsDirectory,
    folderMsg.Attachment?.FileName ?? "none");

try { Directory.Delete(tmpDir, recursive: true); } catch { }

// 12. Расшифровка статуса ✓/✓✓ (тултип «доставлено N/M, прочитано K/M») и тултип участника
if (last is not null)
{
    var vm = new MessageItemViewModel(last, regA.User.Id);
    var tip = vm.StatusTooltip;
    Check("12. status tooltip counts delivered/read", tip.Contains("1/1") && tip.Split("1/1").Length == 3, tip);
    Check("12. own read message shows double check", vm.StatusGlyph == "✓✓" && vm.IsRead, vm.StatusGlyph);
}
var memberVm = new MemberItemViewModel(regU.User);
Check("12. member presence tooltip contains name", memberVm.Tooltip.Contains(memberVm.DisplayName), memberVm.Tooltip);

// 13. Редактирование собственного сообщения: REST + событие message_edited + история + ViewModel
if (received is not null)
{
    const string editedText = "Изменённый текст сообщения";
    var edited = await apiA.EditMessageAsync(general.Id, received.Id, editedText);
    Check("13. edit own message", edited.Text == editedText && !string.IsNullOrEmpty(edited.EditedAt),
        $"text={edited.Text} editedAt={edited.EditedAt}");

    var editEvent = await Task.WhenAny(messageEditedForU.Task, Task.Delay(5000)) == messageEditedForU.Task
        ? messageEditedForU.Task.Result
        : default;
    Check("13. message_edited delivered to group member",
        editEvent.MessageId == received.Id && editEvent.GroupId == general.Id
        && editEvent.Text == editedText && !string.IsNullOrEmpty(editEvent.EditedAt));

    var historyEdited = await apiA.GetHistoryAsync(general.Id, null, 50);
    var persisted = historyEdited.Messages.FirstOrDefault(m => m.Id == received.Id);
    Check("13. edited text persisted in history",
        persisted?.Text == editedText && !string.IsNullOrEmpty(persisted.EditedAt));

    var vmEdited = new MessageItemViewModel(edited, regA.User.Id);
    Check("13. view model displays edited mark and allows own edit", vmEdited.IsEdited && vmEdited.CanEdit);
    if (last is not null)
    {
        var vmPlain = new MessageItemViewModel(last, regA.User.Id);
        vmPlain.ApplyEdit("Текст после события", "2026-12-28T10:00:00.000Z");
        Check("13. ApplyEdit updates text and edited mark",
            vmPlain.Text == "Текст после события" && vmPlain.IsEdited);
    }

    var nonAuthorRejected = false;
    try { await apiU.EditMessageAsync(general.Id, received.Id, "чужое сообщение"); }
    catch (ApiException ex) { nonAuthorRejected = ex.ErrorKey == ErrorKeys.Forbidden && ex.StatusCode == 403; }
    Check("13. non-author cannot edit", nonAuthorRejected);

    var emptyEditRejected = false;
    try { await apiA.EditMessageAsync(general.Id, received.Id, "   "); }
    catch (ApiException ex) { emptyEditRejected = ex.ErrorKey == ErrorKeys.ValidationFailed && ex.StatusCode == 400; }
    Check("13. empty edit rejected", emptyEditRejected);
}

// 14. Сброс пароля администратором: старый токен отозван, WS-сессия завершена, вход только с новым паролем
var userTerminated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
wsU.SessionTerminated += () => userTerminated.TrySetResult(true);
var oldUserToken = apiU.Token!;
var resetUser = await apiA.UpdateAdminUserAsync(regU.User.Id, new AdminUpdateUserRequest { Password = "newsecret123" });
Check("14. admin resets user password", resetUser.Id == regU.User.Id);
Check("14. active user session terminated",
    await Task.WhenAny(userTerminated.Task, Task.Delay(5000)) == userTerminated.Task);
Check("14. general chat notified user disconnected/offline",
    await Task.WhenAny(userDisconnectedForA.Task, Task.Delay(5000)) == userDisconnectedForA.Task);

var oldTokenRejected = false;
apiU.Token = oldUserToken;
try { await apiU.GetMeAsync(); }
catch (ApiException ex) { oldTokenRejected = ex.StatusCode == 401; }
Check("14. old user token rejected", oldTokenRejected);

using (var apiUNew = new ApiClient())
{
    apiUNew.SetServer(baseUrl);
    var loginNew = await apiUNew.LoginAsync(new LoginRequest { Username = regU.User.Username, Password = "newsecret123" });
    Check("14. login with new password works", loginNew.Token.Length > 20);
    var oldPasswordRejected = false;
    try
    {
        using var apiUOld = new ApiClient();
        apiUOld.SetServer(baseUrl);
        await apiUOld.LoginAsync(new LoginRequest { Username = regU.User.Username, Password = "secret123" });
    }
    catch (ApiException ex) { oldPasswordRejected = ex.ErrorKey == ErrorKeys.InvalidPassword; }
    Check("14. old password rejected", oldPasswordRejected);
}

// 15. Нельзя снять роль с последнего администратора
var lastAdminProtected = false;
try { await apiA.UpdateAdminUserAsync(regA.User.Id, new AdminUpdateUserRequest { Role = "user" }); }
catch (ApiException ex) { lastAdminProtected = ex.ErrorKey == ErrorKeys.Forbidden; }
Check("15. last admin cannot be demoted", lastAdminProtected);
Check("15. admin role preserved", (await apiA.GetMeAsync()).Role == "admin");

// 16. Срок хранения серверных данных 0 — автоочистка ничего не удаляет
var cleanupZero = await apiA.UpdateServerCleanupRetentionAsync(0);
Check("16. retention 0 means unlimited", cleanupZero.RetentionDays == 0 && cleanupZero.NextRunAt is null,
    $"days={cleanupZero.RetentionDays} next={cleanupZero.NextRunAt}");
var cleanupRestored = await apiA.UpdateServerCleanupRetentionAsync(90);
Check("16. retention restored", cleanupRestored.RetentionDays == 90);

// 17. Системные оповещения в общем чате включены по умолчанию и переключаются администратором
Check("17. general chat presence notifications enabled by default",
    (await apiA.GetGeneralNotificationsAsync()).Enabled);
var notificationsOff = await apiA.SetGeneralNotificationsAsync(false);
Check("17. general chat presence notifications can be disabled", !notificationsOff.Enabled);
var notificationsOn = await apiA.SetGeneralNotificationsAsync(true);
Check("17. general chat presence notifications can be enabled", notificationsOn.Enabled);

// 18. Создание пользователя уведомляет клиентов о вступлении в «Общую»; удаление — только не первого админа
var extraName = $"extra{suffix}";
var extra = await apiA.CreateAdminUserAsync(new AdminCreateUserRequest
{
    Username = extraName, DisplayName = "Extra User", Password = "secret123", Role = "user"
});
var generalMembers = await apiA.GetGroupMembersAsync(general.Id);
Check("18. new user automatically added to general", generalMembers.Any(u => u.Id == extra.Id));
var membershipEvent = await Task.WhenAny(generalMembershipForA.Task, Task.Delay(5000)) == generalMembershipForA.Task
    ? generalMembershipForA.Task.Result
    : default;
Check("18. clients notified about new general member",
    membershipEvent.GroupId == general.Id && membershipEvent.Action == "member_added" && membershipEvent.UserId == extra.Id);

var firstAdminProtected = false;
try { await apiA.DeleteAdminUserAsync(regA.User.Id); }
catch (ApiException ex) { firstAdminProtected = ex.ErrorKey == ErrorKeys.CannotDeleteFirstAdmin && ex.StatusCode == 403; }
Check("18. first administrator cannot be deleted", firstAdminProtected);

await apiA.DeleteAdminUserAsync(extra.Id);
var deletedUserEvent = await Task.WhenAny(userDeletedForA.Task, Task.Delay(5000)) == userDeletedForA.Task
    ? userDeletedForA.Task.Result
    : -1;
Check("18. user_deleted event delivered", deletedUserEvent == extra.Id);
Check("18. deleted user removed from users list",
    (await apiA.GetUsersAsync()).All(u => u.Id != extra.Id));
Check("18. deleted user removed from general",
    (await apiA.GetGroupMembersAsync(general.Id)).All(u => u.Id != extra.Id));

var extraAdmin = await apiA.CreateAdminUserAsync(new AdminCreateUserRequest
{
    Username = $"extraadmin{suffix}", DisplayName = "Extra Admin", Password = "secret123", Role = "admin"
});
var extraAdminDeleted = false;
try
{
    await apiA.DeleteAdminUserAsync(extraAdmin.Id);
    extraAdminDeleted = (await apiA.GetUsersAsync()).All(u => u.Id != extraAdmin.Id);
}
catch (ApiException) { extraAdminDeleted = false; }
Check("18. another administrator can be deleted", extraAdminDeleted);

// 19. Приватные чаты: создаются по паре, история доступна с другого устройства,
// закрытие скрывает только из списка и не удаляет переписку.
using (var apiU2 = new ApiClient())
{
    apiU2.SetServer(baseUrl);
    var loginU2 = await apiU2.LoginAsync(new LoginRequest { Username = regU.User.Username, Password = "newsecret123" });
    apiU2.Token = loginU2.Token;

    var privateChat = await apiA.OpenPrivateChatAsync(regU.User.Id);
    Check("19. private chat opened by admin", privateChat.IsPrivate && privateChat.MemberCount == 2
        && privateChat.PrivatePartnerId == regU.User.Id && privateChat.PrivatePartnerName == regU.User.DisplayName,
        $"id={privateChat.Id} partner={privateChat.PrivatePartnerName}");

    var privateFromU = await apiU2.OpenPrivateChatAsync(regA.User.Id);
    Check("19. same private chat returned for both users", privateFromU.Id == privateChat.Id && privateFromU.IsPrivate);

    var privateClientId = Guid.NewGuid().ToString("N");
    await wsA.SendAsync(new
    {
        type = WsMessageTypes.SendMessage,
        groupId = privateChat.Id,
        text = "Приватное сообщение между устройствами",
        clientMessageId = privateClientId
    });
    var privateHistory = await apiU2.GetHistoryAsync(privateChat.Id, null, 50);
    for (var attempt = 0; attempt < 20 && privateHistory.Messages.All(m => m.Text != "Приватное сообщение между устройствами"); attempt++)
    {
        await Task.Delay(100);
        privateHistory = await apiU2.GetHistoryAsync(privateChat.Id, null, 50);
    }
    Check("19. private message visible to the other user", privateHistory.Messages.Any(m =>
        m.Text == "Приватное сообщение между устройствами" && m.UserId == regA.User.Id));

    await apiA.ClosePrivateChatAsync(privateChat.Id);
    Check("19. closed private chat hidden in own list",
        (await apiA.GetGroupsAsync()).All(g => g.Id != privateChat.Id));
    Check("19. closed private chat still visible to the other user",
        (await apiU2.GetGroupsAsync()).Any(g => g.Id == privateChat.Id));

    var reopened = await apiA.OpenPrivateChatAsync(regU.User.Id);
    Check("19. reopening returns same private chat", reopened.Id == privateChat.Id);
    Check("19. private chat visible again in list",
        (await apiA.GetGroupsAsync()).Any(g => g.Id == privateChat.Id));
    var historyAfterReopen = await apiA.GetHistoryAsync(reopened.Id, null, 50);
    Check("19. history survives closing and reopening",
        historyAfterReopen.Messages.Any(m => m.Text == "Приватное сообщение между устройствами"));
}

// 20. Обновление клиента через сервер: публикация, проверка версии, скачивание с докачкой,
// контроль SHA-256 и корректная версия, которую клиент сообщает серверу.
{
    Check("20. client reports release version",
        Version.TryParse(MachineInfoProvider.ClientVersion, out var reported) && reported >= new Version(1, 0, 10),
        MachineInfoProvider.ClientVersion);

    var updateDir = Path.Combine(Path.GetTempPath(), "lanto_update_test_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(updateDir);
    try
    {
        var sourcePath = Path.Combine(updateDir, "update.bin");
        var sourceBytes = new byte[200 * 1024];
        new Random(12345).NextBytes(sourceBytes);
        await File.WriteAllBytesAsync(sourcePath, sourceBytes);

        var updatePushed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnUpdatePushed(string type, JsonElement root)
        {
            if (type == WsMessageTypes.ClientUpdateAvailable) updatePushed.TrySetResult(true);
        }
        wsA.MessageReceived += OnUpdatePushed;

        var releaseVersion = MachineInfoProvider.ClientVersion;
        try
        {
            await apiA.PublishClientUpdateAsync(sourcePath, releaseVersion, releaseVersion,
                "Тестовое обновление", "Test update");
            Check("20. publish pushes update notification to connected clients",
                await Task.WhenAny(updatePushed.Task, Task.Delay(3000)) == updatePushed.Task);
        }
        finally
        {
            wsA.MessageReceived -= OnUpdatePushed;
        }

        var oldCheck = await apiA.CheckClientUpdateAsync("1.0.0");
        Check("20. published update is offered to an old client",
            oldCheck.UpdateAvailable && oldCheck.ForceUpdate && oldCheck.Version == releaseVersion
            && oldCheck.Size == sourceBytes.Length && !string.IsNullOrEmpty(oldCheck.Sha256));
        Check("20. published changelog is returned",
            oldCheck.Changelog == "Тестовое обновление" || oldCheck.Changelog == "Test update",
            oldCheck.Changelog ?? "none");
        Check("20. server treats the current client version as up to date",
            !(await apiA.CheckClientUpdateAsync(MachineInfoProvider.ClientVersion)).UpdateAvailable,
            MachineInfoProvider.ClientVersion);

        var updatePartPath = Path.Combine(updateDir, oldCheck.Filename!);
        await File.WriteAllBytesAsync(updatePartPath, sourceBytes[..1000]);
        await apiA.DownloadClientUpdateAsync(updatePartPath, oldCheck.Size, oldCheck.Sha256!);
        Check("20. update downloads with resume and matches published bytes",
            File.ReadAllBytes(updatePartPath).SequenceEqual(sourceBytes));

        var badPartPath = updatePartPath + ".bad";
        var integrityRejected = false;
        try
        {
            await apiA.DownloadClientUpdateAsync(badPartPath, oldCheck.Size, new string('0', 64));
        }
        catch (ApiException ex)
        {
            integrityRejected = ex.ErrorKey == ErrorKeys.FileIntegrityFailed && !File.Exists(badPartPath);
        }
        Check("20. bad SHA-256 rejects and removes the partial download", integrityRejected);

        using var raw = new HttpClient();
        var incompatible = await raw.GetAsync(
            $"{baseUrl}/api/client/check?current_version=99.0.0&protocol_version=0");
        Check("20. incompatible protocol gets HTTP 426",
            (int)incompatible.StatusCode == 426, $"status={(int)incompatible.StatusCode}");
    }
    finally
    {
        try { Directory.Delete(updateDir, recursive: true); } catch { /* временные файлы */ }
    }
}

await wsA.StopAsync();
await wsU.StopAsync();

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"FAILED: {failures}");
return failures == 0 ? 0 : 1;
