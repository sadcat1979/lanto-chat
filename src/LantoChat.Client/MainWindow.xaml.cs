using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using LantoChat.Client.Services;
using LantoChat.Client.ViewModels;

namespace LantoChat.Client;

/// <summary>
/// Главное окно чата: список чатов слева, лента и ввод сообщения справа.
/// Поддерживает drag&amp;drop файлов и папок и вставку файлов/изображений из буфера (Ctrl+V).
/// </summary>
public partial class MainWindow : Window
{
    private INotifyCollectionChanged? _messages;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_messages is not null) _messages.CollectionChanged -= OnMessagesChanged;
        _messages = (DataContext as MainViewModel)?.Messages;
        if (_messages is not null) _messages.CollectionChanged += OnMessagesChanged;
    }

    /// <summary>При добавлении сообщения прокручиваем ленту вниз.</summary>
    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || MessagesList.Items.Count == 0) return;
        MessagesList.ScrollIntoView(MessagesList.Items[MessagesList.Items.Count - 1]);
    }

    /// <summary>Кнопка «Профиль» в левой панели: открыть окно собственного профиля.</summary>
    private void OnProfileClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.RequestProfile();
    }

    /// <summary>Кнопка «Настройки» в левой панели: открыть окно настроек.</summary>
    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.RequestSettings();
    }

    /// <summary>Кнопка «Администрирование» (только для роли admin): открыть админ-панель.</summary>
    private void OnAdminClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.RequestAdmin();
    }

    /// <summary>
    /// Правый клик по участнику в шапке чата: контекстное меню «Открыть профиль».
    /// </summary>
    private void OnMemberRightClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (sender is not FrameworkElement { Tag: MemberItemViewModel member }) return;

        var menu = new ContextMenu();
        var item = new MenuItem
        {
            Header = LocalizationService.Instance["profile.view_user"],
            Command = new RelayCommand(() => vm.RequestUserProfile(member.Id))
        };
        // AutomationId для UI-автоматизации и экранных дикторов.
        System.Windows.Automation.AutomationProperties.SetAutomationId(item, "MemberProfileMenuItem");
        menu.Items.Add(item);
        menu.PlacementTarget = sender as UIElement;
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>Enter — отправить сообщение (Shift+Enter — перенос строки).</summary>
    private void OnDraftKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || (Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;
        if (DataContext is MainViewModel vm && vm.SendCommand.CanExecute(null))
        {
            vm.SendCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Ctrl+V в поле ввода: если в буфере обмена есть файлы или изображение — отправляем их вложениями,
    /// иначе работает обычная вставка текста.
    /// </summary>
    private void OnDraftPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.V || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        if (DataContext is not MainViewModel vm || !vm.HasSelectedGroup) return;

        var paths = GetClipboardAttachmentPaths();
        if (paths.Count == 0) return;

        e.Handled = true;
        _ = vm.SendFilesAsync(paths);
    }

    /// <summary>Пути файлов из буфера обмена; растровое изображение сохраняется во временный PNG.</summary>
    private static List<string> GetClipboardAttachmentPaths()
    {
        var result = new List<string>();
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                foreach (var item in Clipboard.GetFileDropList())
                {
                    if (!string.IsNullOrEmpty(item)) result.Add(item);
                }
                if (result.Count > 0) return result;
            }

            if (Clipboard.ContainsImage())
            {
                var image = Clipboard.GetImage();
                if (image is not null)
                {
                    ClientPaths.Ensure(ClientPaths.Temp);
                    var path = Path.Combine(ClientPaths.Temp, $"paste-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    using (var fs = File.Create(path)) encoder.Save(fs);
                    result.Add(path);
                }
            }
        }
        catch
        {
            // Буфер обмена занят другим приложением — считаем, что вложений нет.
        }
        return result;
    }

    /// <summary>Кнопка «😊»: открыть/закрыть пикер эмодзи.</summary>
    private void OnEmojiButtonClick(object sender, RoutedEventArgs e)
    {
        EmojiPopup.IsOpen = !EmojiPopup.IsOpen;
        if (EmojiPopup.IsOpen) EmojiPickerControl.Reload();
    }

    /// <summary>Эмодзи выбран в пикере: вставляем его в поле ввода в позицию курсора.</summary>
    private void OnEmojiSelected(string emoji)
    {
        if (DataContext is not MainViewModel vm || !vm.HasSelectedGroup) return;
        EmojiPopup.IsOpen = false;

        var start = DraftBox.SelectionStart;
        DraftBox.SelectedText = emoji;
        DraftBox.SelectionStart = start + emoji.Length;
        DraftBox.SelectionLength = 0;
        DraftBox.Focus();
    }

    /// <summary>Сообщение, для которого открыта панель выбора реакции.</summary>
    private MessageItemViewModel? _reactionTarget;

    /// <summary>
    /// Правый клик по сообщению: меню быстрых реакций (цветные эмодзи) и пункт «Ещё эмодзи…»
    /// для выбора любой реакции из пикера.
    /// </summary>
    private void OnMessagesContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        var container = ItemsControl.ContainerFromElement(MessagesList, e.OriginalSource as DependencyObject) as ListBoxItem;
        var message = container?.DataContext as MessageItemViewModel;
        if (message is null || !message.CanReact)
        {
            e.Handled = true;
            return;
        }

        var menu = new ContextMenu();

        // Быстрые реакции: иконка-спрайт, клик — переключить реакцию.
        foreach (var emoji in MainViewModel.QuickReactions)
        {
            var item = new MenuItem
            {
                Header = BuildMenuEmoji(emoji),
                ToolTip = emoji,
                Tag = emoji
            };
            var captured = emoji;
            item.Click += (_, _) => _ = vm.ToggleReactionAsync(message, captured);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());

        // Полный пикер эмодзи для выбора произвольной реакции.
        var more = new MenuItem
        {
            Header = LocalizationService.T("reaction.more"),
            Icon = BuildMenuEmoji("😊")
        };
        more.Click += (_, _) => OpenReactionPicker(message);
        menu.Items.Add(more);

        menu.PlacementTarget = MessagesList;
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>Открыть пикер эмодзи для выбора реакции на сообщении.</summary>
    private void OpenReactionPicker(MessageItemViewModel message)
    {
        _reactionTarget = message;
        ReactionPickerControl.Reload();
        // Popup открываем после закрытия контекстного меню.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ReactionPopup.IsOpen = false;
            ReactionPopup.IsOpen = true;
        }));
    }

    /// <summary>Эмодзи выбран в панели реакции: переключаем реакцию на целевом сообщении.</summary>
    private void OnReactionEmojiSelected(string emoji)
    {
        ReactionPopup.IsOpen = false;
        if (DataContext is MainViewModel vm && _reactionTarget is not null)
            _ = vm.ToggleReactionAsync(_reactionTarget, emoji);
        _reactionTarget = null;
    }

    /// <summary>Цветной спрайт эмодзи для пункта меню (запасной вариант — символ шрифтом).</summary>
    private static FrameworkElement BuildMenuEmoji(string emoji)
    {
        var image = EmojiImageService.Get(emoji);
        if (image is not null)
            return new Image { Source = image, Width = 20, Height = 20, Stretch = Stretch.Uniform };

        return new TextBlock
        {
            Text = emoji,
            FontSize = 16,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Emoji")
        };
    }

    /// <summary>Drag&amp;drop: принимаем только файлы и только при выбранном чате.</summary>
    private void OnDragOver(object sender, DragEventArgs e)
    {
        var canAccept = e.Data.GetDataPresent(DataFormats.FileDrop)
                        && DataContext is MainViewModel vm && vm.HasSelectedGroup;
        e.Effects = canAccept ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>Drop: отправляем перетащенные файлы и папки в текущий чат.</summary>
    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;

        e.Handled = true;
        _ = vm.SendFilesAsync(paths);
    }
}
