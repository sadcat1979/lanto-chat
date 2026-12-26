using System.Windows.Threading;
using LantoChat.Client.Views;

namespace LantoChat.Client.Services;

/// <summary>
/// Показ Toast-уведомлений о новых сообщениях: одно окно в правом нижнем углу,
/// автоматическое скрытие через 5 секунд, клик по уведомлению открывает чат.
/// </summary>
public sealed class ToastService : IDisposable
{
    private static readonly TimeSpan DisplayTime = TimeSpan.FromSeconds(5);

    private readonly DispatcherTimer _timer;
    private ToastWindow? _window;
    private long _groupId;

    /// <summary>Клик по уведомлению: идентификатор чата, который нужно открыть.</summary>
    public event Action<long>? Clicked;

    public ToastService()
    {
        _timer = new DispatcherTimer { Interval = DisplayTime };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            _window?.Hide();
        };
    }

    /// <summary>Показать уведомление о новом сообщении в чате groupId.</summary>
    public void Show(long groupId, string title, string author, string body)
    {
        _groupId = groupId;
        if (_window is null)
        {
            _window = new ToastWindow();
            _window.Clicked += () =>
            {
                _timer.Stop();
                Clicked?.Invoke(_groupId);
            };
        }

        _window.ShowToast(title, author, body);
        _timer.Stop();
        _timer.Start();
    }

    public void Dispose()
    {
        _timer.Stop();
        _window?.Close();
        _window = null;
    }
}
