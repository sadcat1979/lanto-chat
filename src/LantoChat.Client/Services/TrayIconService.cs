using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LantoChat.Client.Services;

/// <summary>
/// Иконка в системном трее и её контекстное меню:
/// Открыть / Настройки / Проверить обновления / Язык (Русский, English) / Выход.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _openItem;
    private readonly ToolStripMenuItem _settingsItem;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly ToolStripMenuItem _checkUpdatesItem;
    private readonly ToolStripMenuItem _languageItem;
    private readonly ToolStripMenuItem _languageRuItem;
    private readonly ToolStripMenuItem _languageEnItem;
    private readonly ToolStripMenuItem _exitItem;

    /// <summary>Сейчас нарисована ли иконка с бейджем непрочитанных.</summary>
    private bool _hasUnread;

    /// <summary>Открыть главное окно (двойной клик по иконке или пункт «Открыть»).</summary>
    public event Action? OpenRequested;

    /// <summary>Открыть окно настроек.</summary>
    public event Action? SettingsRequested;

    /// <summary>Проверить обновления.</summary>
    public event Action? CheckUpdatesRequested;

    /// <summary>Выбран язык интерфейса: "ru" или "en".</summary>
    public event Action<string>? LanguageRequested;

    /// <summary>Выход из приложения.</summary>
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _menu = new ContextMenuStrip();

        _openItem = new ToolStripMenuItem("", null, (_, _) => OpenRequested?.Invoke());
        _settingsItem = new ToolStripMenuItem("", null, (_, _) => SettingsRequested?.Invoke());
        _autoStartItem = new ToolStripMenuItem("", null, (_, _) => ToggleAutoStart());
        _autoStartItem.Checked = SettingsService.Instance.Current.AutoStart;
        _checkUpdatesItem = new ToolStripMenuItem("", null, (_, _) => CheckUpdatesRequested?.Invoke());
        _languageItem = new ToolStripMenuItem();
        _languageRuItem = new ToolStripMenuItem("", null, (_, _) => LanguageRequested?.Invoke("ru"));
        _languageEnItem = new ToolStripMenuItem("", null, (_, _) => LanguageRequested?.Invoke("en"));
        _exitItem = new ToolStripMenuItem("", null, (_, _) => ExitRequested?.Invoke());

        _languageItem.DropDownItems.Add(_languageRuItem);
        _languageItem.DropDownItems.Add(_languageEnItem);

        _menu.Items.Add(_openItem);
        _menu.Items.Add(_settingsItem);
        _menu.Items.Add(_autoStartItem);
        _menu.Items.Add(_checkUpdatesItem);
        _menu.Items.Add(_languageItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_exitItem);

        _icon = new NotifyIcon
        {
            Icon = CreateTrayIcon(false),
            Visible = true,
            ContextMenuStrip = _menu
        };
        _icon.DoubleClick += (_, _) => OpenRequested?.Invoke();

        RefreshLocalization();
    }

    /// <summary>Обновить подписи пунктов меню и подсказку при смене языка.</summary>
    public void RefreshLocalization()
    {
        var loc = LocalizationService.Instance;
        _openItem.Text = loc["tray.open"];
        _settingsItem.Text = loc["tray.settings"];
        _autoStartItem.Text = loc["tray.autostart"];
        _checkUpdatesItem.Text = loc["tray.check_updates"];
        _languageItem.Text = loc["tray.language"];
        _languageRuItem.Text = loc["language.ru"];
        _languageEnItem.Text = loc["language.en"];
        _exitItem.Text = loc["tray.exit"];
        _icon.Text = loc["app.title"];
    }

    /// <summary>Переключить автозапуск из контекстного меню трея: ключ реестра + сохранение настройки.</summary>
    private void ToggleAutoStart()
    {
        var settings = SettingsService.Instance.Current;
        settings.AutoStart = !settings.AutoStart;
        AutoStartService.Apply(settings.AutoStart);
        _autoStartItem.Checked = settings.AutoStart;
        _ = SettingsService.Instance.SaveAsync(settings);
    }

    /// <summary>Показать всплывающую подсказку Windows (например, «свёрнуто в трей»).</summary>
    public void ShowBalloon(string title, string text)
    {
        try
        {
            _icon.ShowBalloonTip(3000, title, text, ToolTipIcon.Info);
        }
        catch
        {
            // Подсказка не критична.
        }
    }

    /// <summary>
    /// Переключить иконку трее: с красным бейджем, если есть непрочитанные сообщения,
    /// и обычную — когда всё прочитано. Вызывается из MainViewModel при смене счётчиков.
    /// </summary>
    public void SetUnread(bool hasUnread)
    {
        if (_hasUnread == hasUnread) return;
        _hasUnread = hasUnread;
        // Прежнюю иконку не диспозим сразу: Shell мог ещё держать её handle,
        // немедленное освобождение приводило к сбою процесса. Освобождение
        // выполняет финализатор Icon через GC.
        _icon.Icon = CreateTrayIcon(hasUnread);
    }

    /// <summary>Нарисовать иконку: синий круг с белой буквой L; при hasUnread — красный бейдж.</summary>
    private static Icon CreateTrayIcon(bool hasUnread)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var brush = new SolidBrush(Color.FromArgb(37, 99, 235));
            g.FillEllipse(brush, 1, 1, 30, 30);
            using var font = new Font("Segoe UI", 18, FontStyle.Bold, GraphicsUnit.Pixel);
            using var white = new SolidBrush(Color.White);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("L", font, white, new RectangleF(0, 0, 32, 32), format);

            if (hasUnread)
            {
                // Красный бейдж непрочитанных в правом верхнем углу с белой обводкой.
                using var badge = new SolidBrush(Color.FromArgb(239, 68, 68));
                using var border = new Pen(Color.White, 2);
                g.FillEllipse(badge, 18, 2, 13, 13);
                g.DrawEllipse(border, 18, 2, 13, 13);
            }
        }
        var handle = bitmap.GetHicon();
        using var temp = Icon.FromHandle(handle);
        return (Icon)temp.Clone();
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}
