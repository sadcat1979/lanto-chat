using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LantoChat.Client.Models;
using LantoChat.Client.Services;

namespace LantoChat.Client.Controls;

/// <summary>
/// Пикер эмодзи: вкладки категорий (история недавних + 9 категорий из EmojiData),
/// сетка кнопок с цветными спрайтами Twemoji. Используется в поле ввода и в панели реакций.
/// </summary>
public partial class EmojiPicker : UserControl
{
    private const int RecentIndex = -1;

    /// <summary>Символ-иконка вкладки «Недавние» (часы).</summary>
    private const string RecentIcon = "🕘";

    private int _selectedIndex = RecentIndex;
    private readonly List<Button> _tabButtons = new();

    /// <summary>Выбран эмодзи (символ).</summary>
    public event Action<string>? EmojiSelected;

    public EmojiPicker()
    {
        InitializeComponent();
        EmojiHistoryService.Instance.Changed += OnHistoryChanged;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        Loaded += (_, _) => BuildTabs();
        Unloaded += (_, _) =>
        {
            EmojiHistoryService.Instance.Changed -= OnHistoryChanged;
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        };
        BuildTabs();
    }

    /// <summary>Перестроить вкладки и обновить подписи после смены языка или открытия пикера.</summary>
    public void Reload()
    {
        BuildTabs();
        ShowCategory(_selectedIndex);
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            if (_selectedIndex == RecentIndex) ShowCategory(RecentIndex);
        });
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.Invoke(BuildTabs);

    /// <summary>Создать кнопки вкладок: «Недавние» и все категории.</summary>
    private void BuildTabs()
    {
        _tabButtons.Clear();
        TabsPanel.Children.Clear();

        AddTab(RecentIndex, RecentIcon, LocalizationService.T("emoji.recent"));
        for (var i = 0; i < EmojiData.Categories.Count; i++)
        {
            var category = EmojiData.Categories[i];
            AddTab(i, category.Icon, LocalizationService.T(category.TitleKey));
        }

        ShowCategory(_selectedIndex);
    }

    private void AddTab(int index, string icon, string tooltip)
    {
        var button = new Button
        {
            Content = CreateEmojiVisual(icon, 18),
            ToolTip = tooltip,
            Tag = index,
            Width = 34,
            Height = 30,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Padding = new Thickness(0)
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(button, "EmojiTab" + index);
        button.Click += (_, _) => ShowCategory(index);
        _tabButtons.Add(button);
        TabsPanel.Children.Add(button);
    }

    /// <summary>Показать эмодзи категории (RecentIndex — история недавних).</summary>
    private void ShowCategory(int index)
    {
        _selectedIndex = index;

        // Подсветка активной вкладки.
        foreach (var tab in _tabButtons)
        {
            var active = (int)tab.Tag == index;
            tab.Background = active ? new SolidColorBrush(Color.FromRgb(0xE0, 0xE7, 0xFF)) : Brushes.Transparent;
            tab.BorderBrush = active ? new SolidColorBrush(Color.FromRgb(0x93, 0xC5, 0xFD)) : Brushes.Transparent;
            tab.BorderThickness = active ? new Thickness(1) : new Thickness(0);
        }

        IReadOnlyList<string> emojis = index == RecentIndex
            ? EmojiHistoryService.Instance.Recent
            : EmojiData.Categories[index].Emojis;

        EmojiPanel.Children.Clear();
        var position = 0;
        foreach (var emoji in emojis) EmojiPanel.Children.Add(CreateEmojiButton(emoji, position++));

        var empty = emojis.Count == 0;
        EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = LocalizationService.T("emoji.no_recent");
        EmojiPanel.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    private Button CreateEmojiButton(string emoji, int position)
    {
        var button = new Button
        {
            Content = CreateEmojiVisual(emoji, 22),
            ToolTip = emoji,
            Width = 32,
            Height = 32,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Padding = new Thickness(0)
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(button, "Emoji" + position);
        button.Click += async (_, _) =>
        {
            EmojiSelected?.Invoke(emoji);
            await EmojiHistoryService.Instance.AddAsync(emoji).ConfigureAwait(false);
        };
        return button;
    }

    /// <summary>Цветной спрайт эмодзи; если спрайта нет — символ шрифтом Segoe UI Emoji.</summary>
    private static FrameworkElement CreateEmojiVisual(string emoji, double size)
    {
        var image = EmojiImageService.Get(emoji);
        if (image is not null)
        {
            return new Image
            {
                Source = image,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
        }
        return new TextBlock
        {
            Text = emoji,
            FontSize = size - 2,
            FontFamily = new FontFamily("Segoe UI Emoji"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }
}
