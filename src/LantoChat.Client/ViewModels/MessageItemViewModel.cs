using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using LantoChat.Client.Services;
using LantoChat.Shared;

namespace LantoChat.Client.ViewModels;

/// <summary>
/// Сообщение в ленте: автор, текст (для системных событий — локализованный), время,
/// статус доставки/прочтения (✓ / ✓✓), состояние оптимистичной отправки,
/// вложение (имя, размер, превью изображения) и прогресс загрузки/скачивания.
/// </summary>
public sealed partial class MessageItemViewModel : ObservableObject
{
    private static LocalizationService Loc => LocalizationService.Instance;

    /// <summary>Расширения, для которых показывается превью изображения.</summary>
    private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };

    private readonly long _currentUserId;
    private readonly bool _isAdmin;
    private ImageSource? _preview;
    private bool _isDownloading;

    /// <summary>Статусы получателей сообщения (userId → sent/delivered/read) для расшифровки ✓/✓✓.</summary>
    private List<ReceiptDto> _receipts = new();

    public MessageItemViewModel(MessageDto dto, long currentUserId, bool pending = false, bool isAdmin = false)
    {
        _currentUserId = currentUserId;
        _isAdmin = isAdmin;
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

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private bool _hasProgress;

    [ObservableProperty]
    private string _progressLabel = "";

    /// <summary>Исходный DTO (нужен следующим этапам: вложения, реакции).</summary>
    public MessageDto? Dto { get; private set; }

    /// <summary>«Пилюли» реакций под сообщением (в порядке первого появления).</summary>
    public ObservableCollection<ReactionPillViewModel> Reactions { get; } = new();

    /// <summary>Есть ли у сообщения реакции (показывать строку пилюль).</summary>
    public bool HasReactions => Reactions.Count > 0;

    /// <summary>Можно ставить реакции (сообщение подтверждено сервером и не системное).</summary>
    public bool CanReact => Id > 0 && !IsSystem;

    /// <summary>Можно удалить сообщение: подтверждено сервером, не системное, автор сообщения или администратор.</summary>
    public bool CanDelete => Id > 0 && !IsSystem && (IsOwn || _isAdmin);

    /// <summary>Можно редактировать сообщение: подтверждённое собственное текстовое сообщение.</summary>
    public bool CanEdit => Id > 0 && !IsSystem && Kind == "text" && IsOwn;

    /// <summary>Сообщение было отредактировано автором (показываем пометку «изменено»).</summary>
    public bool IsEdited => !string.IsNullOrEmpty(Dto?.EditedAt);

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

    /// <summary>
    /// Расшифровка статуса для тултипа: «Доставлено 3/3, прочитано 2/3»
    /// (считаются только получатели — участники чата, кроме отправителя).
    /// </summary>
    public string StatusTooltip
    {
        get
        {
            var others = _receipts.Where(r => r.UserId != _currentUserId).ToList();
            if (others.Count == 0) return Loc["status.sent_only"];
            var delivered = others.Count(r => r.Status is "delivered" or "read");
            var read = others.Count(r => r.Status == "read");
            return Loc.Format("status.tooltip", delivered, others.Count, read, others.Count);
        }
    }

    /// <summary>Показывать ли статус (только свои обычные сообщения).</summary>
    public bool HasStatus => IsOwn && !IsSystem && !IsPending && !IsFailed && !string.IsNullOrEmpty(StatusGlyph);

    /// <summary>Подпись состояния оптимистичной отправки.</summary>
    public string PendingText => IsFailed ? Loc["message.failed"] : IsPending ? Loc["message.pending"] : "";

    /// <summary>Показывать подпись состояния отправки (при активном прогрессе её заменяет ProgressLabel).</summary>
    public bool HasPendingText => (IsPending || IsFailed) && !HasProgress;

    // ---------- Вложение ----------

    /// <summary>Сообщение является файлом/папкой.</summary>
    public bool IsFile => Kind == "file" && Dto?.Attachment is not null;

    /// <summary>Вложение — изображение (показываем превью).</summary>
    public bool IsImage => IsFile && ImageExtensions.Contains(
        Path.GetExtension(Dto!.Attachment!.FileName).ToLowerInvariant());

    /// <summary>Имя файла вложения.</summary>
    public string AttachmentName => Dto?.Attachment?.FileName ?? "";

    /// <summary>Размер вложения в удобных единицах (Б/КБ/МБ/ГБ).</summary>
    public string AttachmentSizeText => IsFile ? FormatSize(Dto!.Attachment!.Size) : "";

    /// <summary>Подпись, отправленная вместе с файлом (может быть пустой).</summary>
    public string AttachmentCaption => Dto?.Text ?? "";

    public bool HasAttachmentCaption => IsFile && !string.IsNullOrEmpty(AttachmentCaption);

    /// <summary>Локальный путь к файлу: исходный у отправителя, скачанный у получателя.</summary>
    public string? LocalPath { get; private set; }

    /// <summary>Файл доступен локально (можно открыть/показать превью).</summary>
    public bool HasLocalFile => !string.IsNullOrEmpty(LocalPath) && File.Exists(LocalPath);

    /// <summary>Можно скачать вложение (есть идентификатор на сервере и файла ещё нет локально).</summary>
    public bool CanDownload => IsFile && Id > 0 && !HasLocalFile && !_isDownloading;

    /// <summary>Превью изображения (только для изображений с локальным файлом).</summary>
    public ImageSource? Preview => _preview;

    public bool HasPreview => _preview is not null;

    /// <summary>Показывать обычный текст (не системный и не файл).</summary>
    public bool IsPlainText => !IsSystem && !IsFile;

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
        _receipts = dto.Receipts ?? new List<ReceiptDto>();

        if (dto.Id > 0)
        {
            IsPending = false;
            IsFailed = false;
        }

        RaiseStatusChanged();
        RaiseAttachmentChanged();
        OnPropertyChanged(nameof(CanReact));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(IsEdited));

        if (dto.Reactions is not null) ApplyReactions(dto.Reactions);
    }

    /// <summary>
    /// Применить список реакций из DTO сообщения (история): Emoji, Count, Mine.
    /// </summary>
    public void ApplyReactions(IEnumerable<ReactionDto> reactions)
    {
        Reactions.Clear();
        foreach (var reaction in reactions)
        {
            if (reaction.Count <= 0 || string.IsNullOrEmpty(reaction.Emoji)) continue;
            Reactions.Add(new ReactionPillViewModel(Id, reaction.Emoji, reaction.Count, reaction.Mine));
        }
        OnPropertyChanged(nameof(HasReactions));
    }

    /// <summary>
    /// Применить реакции из события reaction_changed: Emoji + список userIds;
    /// «моя» реакция определяется по текущему пользователю.
    /// </summary>
    public void ApplyReactions(IEnumerable<ReactionGroupDto> reactions)
    {
        Reactions.Clear();
        foreach (var group in reactions)
        {
            if (group.Count <= 0 || string.IsNullOrEmpty(group.Emoji)) continue;
            var mine = group.UserIds?.Contains(_currentUserId) ?? false;
            Reactions.Add(new ReactionPillViewModel(Id, group.Emoji, group.Count, mine));
        }
        OnPropertyChanged(nameof(HasReactions));
    }

    /// <summary>Обновить статус сообщения (message_status_changed) без списка статусов получателей.</summary>
    public void ApplyStatus(string? status)
    {
        Status = status;
        RaiseStatusChanged();
    }

    /// <summary>
    /// Обновить статус и полный список статусов получателей из message_status_changed
    /// (для тултипа «доставлено N/M, прочитано K/M»).
    /// </summary>
    public void ApplyStatus(string? status, IEnumerable<ReceiptDto>? receipts)
    {
        Status = status;
        if (receipts is not null) _receipts = receipts.ToList();
        RaiseStatusChanged();
    }

    /// <summary>Применить изменение текста сообщения (ответ PUT или событие message_edited).</summary>
    public void ApplyEdit(string? text, string? editedAt)
    {
        if (IsSystem) return;
        if (Dto is not null)
        {
            Dto.Text = text;
            Dto.EditedAt = editedAt;
        }
        Text = text ?? "";
        OnPropertyChanged(nameof(IsEdited));
        OnPropertyChanged(nameof(AttachmentCaption));
        OnPropertyChanged(nameof(HasAttachmentCaption));
    }

    /// <summary>Обновить отображаемое имя автора (пользователь переименовал себя).</summary>
    public void ApplyAuthorName(string? authorName)
    {
        if (string.IsNullOrEmpty(authorName)) return;
        if (Dto is not null) Dto.UserName = authorName;
        Author = authorName;
        if (IsSystem) Text = FormatSystemEvent(Dto?.SystemEvent, Author);
    }

    /// <summary>Автор сообщения удалён: показываем стандартную подпись вместо имени.</summary>
    public void MarkAuthorDeleted()
    {
        if (Dto is not null)
        {
            Dto.UserId = null;
            Dto.UserName = null;
        }
        Author = Loc["main.unknown_user"];
        if (IsSystem) Text = FormatSystemEvent(Dto?.SystemEvent, Author);
    }

    /// <summary>Отметить сообщение как неотправленное (сервер вернул error или загрузка не удалась).</summary>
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
        OnPropertyChanged(nameof(AttachmentSizeText));
        OnPropertyChanged(nameof(StatusTooltip));
        foreach (var pill in Reactions) pill.RefreshLocalization();
    }

    // ---------- Прогресс и локальный файл ----------

    /// <summary>Обновить прогресс отправки файла.</summary>
    public void SetUploadProgress(long done, long total)
    {
        SetProgress("attach.uploading", done, total);
    }

    /// <summary>Обновить прогресс скачивания файла.</summary>
    public void SetDownloadProgress(long done, long total)
    {
        SetProgress("attach.downloading", done, total);
    }

    private void SetProgress(string labelKey, long done, long total)
    {
        ProgressPercent = total > 0 ? Math.Min(100.0, done * 100.0 / total) : 0;
        HasProgress = true;
        ProgressLabel = $"{Loc[labelKey]} {ProgressPercent:0}%";
        OnPropertyChanged(nameof(HasPendingText));
    }

    /// <summary>Скрыть индикатор прогресса.</summary>
    public void ClearProgress()
    {
        HasProgress = false;
        ProgressPercent = 0;
        ProgressLabel = "";
        _isDownloading = false;
        OnPropertyChanged(nameof(HasPendingText));
        OnPropertyChanged(nameof(CanDownload));
    }

    /// <summary>Начать скачивание: кнопка «Скачать» блокируется до завершения.</summary>
    public void BeginDownload()
    {
        _isDownloading = true;
        OnPropertyChanged(nameof(CanDownload));
    }

    /// <summary>Указать локальный файл вложения (исходный при отправке или скачанный).</summary>
    public void SetLocalFile(string? path)
    {
        LocalPath = path;
        _preview = BuildPreview(path);
        _isDownloading = false;
        OnPropertyChanged(nameof(HasLocalFile));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(HasPreview));
    }

    /// <summary>Загрузить превью изображения (декодирование с уменьшением до 320 px по ширине, файл не блокируется).</summary>
    private ImageSource? BuildPreview(string? path)
    {
        if (!IsImage || string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 320;
            bitmap.UriSource = new Uri(path);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            // Повреждённое или неподдерживаемое изображение — превью не показываем.
            return null;
        }
    }

    private void RaiseStatusChanged()
    {
        OnPropertyChanged(nameof(StatusGlyph));
        OnPropertyChanged(nameof(IsRead));
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(PendingText));
        OnPropertyChanged(nameof(HasPendingText));
        OnPropertyChanged(nameof(StatusTooltip));
    }

    private void RaiseAttachmentChanged()
    {
        OnPropertyChanged(nameof(IsFile));
        OnPropertyChanged(nameof(IsImage));
        OnPropertyChanged(nameof(IsPlainText));
        OnPropertyChanged(nameof(AttachmentName));
        OnPropertyChanged(nameof(AttachmentSizeText));
        OnPropertyChanged(nameof(AttachmentCaption));
        OnPropertyChanged(nameof(HasAttachmentCaption));
        OnPropertyChanged(nameof(CanDownload));
        if (_preview is null && LocalPath is not null)
        {
            _preview = BuildPreview(LocalPath);
            OnPropertyChanged(nameof(Preview));
            OnPropertyChanged(nameof(HasPreview));
        }
    }

    /// <summary>Размер файла в удобных единицах с локализованной подписью.</summary>
    private static string FormatSize(long bytes)
    {
        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        const double gb = mb * 1024.0;
        if (bytes < kb) return string.Format(Loc["attach.size_b"], bytes);
        if (bytes < mb) return string.Format(Loc["attach.size_kb"], (bytes / kb).ToString("0.#", CultureInfo.InvariantCulture));
        if (bytes < gb) return string.Format(Loc["attach.size_mb"], (bytes / mb).ToString("0.##", CultureInfo.InvariantCulture));
        return string.Format(Loc["attach.size_gb"], (bytes / gb).ToString("0.##", CultureInfo.InvariantCulture));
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
            SystemEvents.UserConnected => "system.user_connected",
            SystemEvents.UserDisconnected => "system.user_disconnected",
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
