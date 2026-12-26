using System.Collections.Specialized;
using System.Windows;
using System.Windows.Input;
using LantoChat.Client.ViewModels;

namespace LantoChat.Client;

/// <summary>Главное окно чата: список чатов слева, лента и ввод сообщения справа.</summary>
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
}
