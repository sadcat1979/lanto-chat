using System.Runtime.InteropServices;

namespace LantoChat.Client.Services;

/// <summary>
/// Отслеживание активности пользователя на компьютере через GetLastInputInfo (Win32):
/// время последнего ввода с клавиатуры или мыши. Если пользователь не проявлял активности
/// дольше Protocol.AwayAfterSeconds (60 с), клиент сообщает серверу active = false
/// в очередном heartbeat, и сервер переводит присутствие в away.
/// </summary>
public static class ActivityMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    /// <summary>Сколько секунд прошло с последнего ввода пользователя (0 при ошибке).</summary>
    public static int IdleSeconds
    {
        get
        {
            try
            {
                var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
                if (!GetLastInputInfo(ref info)) return 0;
                // dwTime — время последнего ввода в миллисекундах в формате GetTickCount (32 бита, с переполнением).
                var now = unchecked((uint)Environment.TickCount);
                var idleMs = unchecked(now - info.dwTime);
                return (int)(idleMs / 1000);
            }
            catch
            {
                return 0;
            }
        }
    }

    /// <summary>Пользователь активен: последний ввод был не раньше, чем awayAfterSeconds назад.</summary>
    public static bool IsUserActive(int awayAfterSeconds = LantoChat.Shared.Protocol.AwayAfterSeconds) =>
        IdleSeconds < awayAfterSeconds;
}
