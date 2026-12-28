using System.Collections.Specialized;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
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
    private ObservableCollection<MessageItemViewModel>? _messages;
    private MainViewModel? _viewModel;
    private bool _loadingOlderMessages;
    private bool _scrollToEndScheduled;

    public MainWindow()
    {
        InitializeComponent();
        var width = SettingsService.Instance.Current.GroupsPaneWidth;
        if (width >= 180 && width <= 600)
            GroupsColumn.Width = new GridLength(width, GridUnitType.Pixel);
        ApplyRightPanel(SettingsService.Instance.Current.RightPanelOpen);
        MessagesList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnMessagesScrollChanged));
        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>При прокрутке диалога вверх догрузить предыдущую страницу истории, сохранив позицию.</summary>
    private async void OnMessagesScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_loadingOlderMessages || e.OriginalSource is not ScrollViewer scroll) return;
        if (e.ExtentHeightChange != 0 || e.VerticalChange >= 0 || scroll.VerticalOffset > 1) return;
        if (DataContext is not MainViewModel vm || !vm.ShowLoadMore || vm.IsLoadingHistory) return;

        _loadingOlderMessages = true;
        var oldExtent = e.ExtentHeight;
        var oldOffset = scroll.VerticalOffset;
        try
        {
            await vm.LoadOlderMessagesAsync();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            var added = scroll.ExtentHeight - oldExtent;
            if (added > 0) scroll.ScrollToVerticalOffset(oldOffset + added);
        }
        finally
        {
            _loadingOlderMessages = false;
        }
    }

    /// <summary>Запомнить новую ширину панели групп в settings.json.</summary>
    private void OnGroupsSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        var width = Math.Clamp(GroupsColumn.ActualWidth, 180, 600);
        var settings = SettingsService.Instance.Current;
        if (Math.Abs(settings.GroupsPaneWidth - width) < 0.5) return;
        settings.GroupsPaneWidth = width;
        _ = SettingsService.Instance.SaveAsync(settings);
    }

    /// <summary>Показать/скрыть правую панель и запомнить состояние.</summary>
    private void OnToggleRightPanelClick(object sender, RoutedEventArgs e)
    {
        var settings = SettingsService.Instance.Current;
        settings.RightPanelOpen = !settings.RightPanelOpen;
        ApplyRightPanel(settings.RightPanelOpen);
        _ = SettingsService.Instance.SaveAsync(settings);
    }

    /// <summary>Применить состояние правой панели; при открытии восстановить сохранённую ширину.</summary>
    private void ApplyRightPanel(bool open)
    {
        if (open)
        {
            var width = Math.Clamp(SettingsService.Instance.Current.RightPanelWidth, 180, 600);
            RightPanelColumn.MinWidth = 180;
            RightPanelColumn.MaxWidth = 600;
            RightPanelColumn.Width = new GridLength(width, GridUnitType.Pixel);
            RightPanel.Visibility = Visibility.Visible;
            RightSplitter.Visibility = Visibility.Visible;
        }
        else
        {
            RightPanelColumn.MinWidth = 0;
            RightPanelColumn.MaxWidth = 0;
            RightPanelColumn.Width = new GridLength(0);
            RightPanel.Visibility = Visibility.Collapsed;
            RightSplitter.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Запомнить новую ширину правой панели в settings.json.</summary>
    private void OnRightSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        var width = Math.Clamp(RightPanelColumn.ActualWidth, 180, 600);
        var settings = SettingsService.Instance.Current;
        if (Math.Abs(settings.RightPanelWidth - width) < 0.5) return;
        settings.RightPanelWidth = width;
        _ = SettingsService.Instance.SaveAsync(settings);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_messages is not null) _messages.CollectionChanged -= OnMessagesChanged;
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = DataContext as MainViewModel;
        _messages = _viewModel?.Messages;
        if (_messages is not null) _messages.CollectionChanged += OnMessagesChanged;
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    /// <summary>После замены коллекции сообщений подписаться на неё и прокрутить ленту вниз.</summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.Messages)) return;
        if (_messages is not null) _messages.CollectionChanged -= OnMessagesChanged;
        _messages = _viewModel?.Messages;
        if (_messages is not null) _messages.CollectionChanged += OnMessagesChanged;

        var expected = _messages;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!ReferenceEquals(_viewModel?.Messages, expected)) return;
            MessagesList.UpdateLayout();
            if (MessagesList.Items.Count > 0)
                MessagesList.ScrollIntoView(MessagesList.Items[MessagesList.Items.Count - 1]);
        }), DispatcherPriority.ContextIdle);
    }

    /// <summary>При добавлении нового сообщения в конец прокручиваем ленту вниз.</summary>
    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || MessagesList.Items.Count == 0) return;
        // Подгрузка старых сообщений вставляет их в начало — прокрутку сохраняет OnMessagesScrollChanged.
        if (e.NewStartingIndex < 0 || e.NewStartingIndex + (e.NewItems?.Count ?? 1) < MessagesList.Items.Count) return;
        // Нельзя вызывать ScrollIntoView синхронно внутри CollectionChanged: ListBox ещё не
        // обработал добавление, и повторный вход в генерацию контейнеров создаёт второй
        // визуальный ListBoxItem для того же сообщения (видимый дубль пузыря).
        if (_scrollToEndScheduled) return;
        _scrollToEndScheduled = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _scrollToEndScheduled = false;
            if (MessagesList.Items.Count > 0)
                MessagesList.ScrollIntoView(MessagesList.Items[MessagesList.Items.Count - 1]);
        }), DispatcherPriority.ContextIdle);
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

    /// <summary>Открыть полный профиль собеседника приватного чата из правой панели.</summary>
    private void OnOpenPrivatePartnerProfileClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.PrivatePartner is { } partner)
            vm.RequestUserProfile(partner.Id);
    }

    /// <summary>Клик или Enter/Space по участнику группы в правой панели — открыть приватный чат с ним.</summary>
    private void OnMemberClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (sender is not FrameworkElement { Tag: MemberItemViewModel member }) return;
        _ = vm.OpenPrivateChatWithAsync(member.Id);
        e.Handled = true;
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
    /// Правый клик по сообщению: горизонтальная полоса быстрых реакций (эмодзи-кнопки)
    /// и кнопка «Ещё эмодзи…» для выбора любой реакции из пикера.
    /// </summary>
    private void OnMessagesContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        var container = ItemsControl.ContainerFromElement(MessagesList, e.OriginalSource as DependencyObject) as ListBoxItem;
        var message = container?.DataContext as MessageItemViewModel;
        if (message is null || (!message.CanReact && !message.CanEdit && !message.CanDelete))
        {
            e.Handled = true;
            return;
        }

        ReactionBarPanel.Children.Clear();

        if (message.CanReact)
        {
            // Быстрые реакции: клик — переключить реакцию на сообщении.
            foreach (var emoji in MainViewModel.QuickReactions)
            {
                var captured = emoji;
                var button = CreateReactionBarButton(BuildMenuEmoji(emoji), emoji);
                button.Click += (_, _) =>
                {
                    ReactionBarPopup.IsOpen = false;
                    _ = vm.ToggleReactionAsync(message, captured);
                };
                ReactionBarPanel.Children.Add(button);
            }

            // Разделитель перед пунктом «Ещё эмодзи…».
            AddReactionBarSeparator();

            // Полный пикер эмодзи для выбора произвольной реакции.
            var more = CreateReactionBarButton(BuildMenuEmoji("😊"), LocalizationService.T("reaction.more"));
            more.Click += (_, _) =>
            {
                ReactionBarPopup.IsOpen = false;
                OpenReactionPicker(message);
            };
            ReactionBarPanel.Children.Add(more);
        }

        // Редактирование собственного сообщения — правый клик → иконка карандаша.
        if (message.CanEdit)
        {
            if (ReactionBarPanel.Children.Count > 0) AddReactionBarSeparator();
            var edit = CreateReactionBarButton(BuildMenuEmoji("✏"), LocalizationService.T("message.edit"));
            edit.Click += (_, _) =>
            {
                ReactionBarPopup.IsOpen = false;
                OpenEditMessageDialog(vm, message);
            };
            ReactionBarPanel.Children.Add(edit);
        }

        // Удаление сообщения (автор или администратор) — правый клик → иконка корзины.
        if (message.CanDelete)
        {
            if (ReactionBarPanel.Children.Count > 0) AddReactionBarSeparator();
            var remove = CreateReactionBarButton(BuildMenuEmoji("🗑"), LocalizationService.T("message.delete"));
            remove.Click += (_, _) =>
            {
                ReactionBarPopup.IsOpen = false;
                var answer = MessageBox.Show(this, LocalizationService.T("message.delete_confirm"),
                    LocalizationService.T("app.title"), MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Yes) _ = vm.DeleteMessageAsync(message);
            };
            ReactionBarPanel.Children.Add(remove);
        }

        ReactionBarPopup.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>Открыть диалог редактирования текста сообщения и отправить изменения на сервер.</summary>
    private void OpenEditMessageDialog(MainViewModel vm, MessageItemViewModel message)
    {
        var dialog = new Views.EditMessageWindow(message.Text) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        var text = dialog.MessageText.Trim();
        if (text.Length == 0 || text == message.Text) return;
        _ = vm.EditMessageAsync(message, text);
    }

    /// <summary>Вертикальный разделитель в полосе реакций.</summary>
    private void AddReactionBarSeparator() => ReactionBarPanel.Children.Add(new Border
    {
        Width = 1,
        Height = 20,
        Background = new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB)),
        Margin = new Thickness(5, 2, 5, 2)
    });

    /// <summary>Кнопка в полосе реакций: прозрачная, без рамки, с иконкой эмодзи.</summary>
    private static Button CreateReactionBarButton(FrameworkElement content, string toolTip) => new()
    {
        Content = content,
        ToolTip = toolTip,
        Padding = new Thickness(5, 3, 5, 3),
        Margin = new Thickness(1, 0, 1, 0),
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Cursor = Cursors.Hand
    };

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
