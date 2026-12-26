using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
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
