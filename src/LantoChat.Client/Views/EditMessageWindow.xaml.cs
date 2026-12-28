using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LantoChat.Client.Views;

/// <summary>Диалог редактирования текста собственного сообщения.</summary>
public partial class EditMessageWindow : Window
{
    public EditMessageWindow(string initialText)
    {
        InitializeComponent();
        TextEditor.Text = initialText;
        Loaded += (_, _) =>
        {
            TextEditor.Focus();
            TextEditor.SelectAll();
        };
    }

    /// <summary>Новый текст сообщения (как введён в поле).</summary>
    public string MessageText => TextEditor.Text;

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        SaveButton.IsEnabled = !string.IsNullOrWhiteSpace(TextEditor.Text);
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TextEditor.Text)) return;
        DialogResult = true;
    }

    /// <summary>Ctrl+Enter сохраняет сообщение, обычный Enter вставляет перенос строки.</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        if (!string.IsNullOrWhiteSpace(TextEditor.Text)) DialogResult = true;
        e.Handled = true;
    }
}
