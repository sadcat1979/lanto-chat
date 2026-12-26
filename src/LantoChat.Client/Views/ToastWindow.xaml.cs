using System.Windows;
using System.Windows.Input;

namespace LantoChat.Client.Views;

/// <summary>Всплывающее уведомление о новом сообщении в правом нижнем углу экрана.</summary>
public partial class ToastWindow : Window
{
    /// <summary>Клик по уведомлению (открыть чат).</summary>
    public event Action? Clicked;

    public ToastWindow()
    {
        InitializeComponent();
        // После пересчёта размеров (текст мог измениться) заново прижимаем окно к правому нижнему углу.
        SizeChanged += (_, _) => PlaceBottomRight();
    }

    /// <summary>Задать содержимое уведомления и разместить окно в правом нижнем углу рабочей области.</summary>
    public void ShowToast(string title, string author, string body)
    {
        TitleText.Text = title;
        AuthorText.Text = author;
        BodyText.Text = body;

        // Показываем, не забирая фокус (ShowActivated=False в XAML).
        if (!IsVisible) Show();
        UpdateLayout();
        PlaceBottomRight();
    }

    /// <summary>
    /// Прижать окно к правому нижнему углу рабочей области.
    /// Ширина окна фиксирована (Width), высота подстраивается под содержимое, поэтому
    /// для позиционирования используем Width/ActualHeight (ActualWidth до первой раскладки может быть 0).
    /// </summary>
    private void PlaceBottomRight()
    {
        var area = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : 100;
        Left = area.Right - width - 8;
        Top = area.Bottom - height - 8;
    }

    private void OnBodyClick(object sender, MouseButtonEventArgs e)
    {
        Clicked?.Invoke();
        Hide();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();
}
