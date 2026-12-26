namespace LantoChat.Server.Services;

/// <summary>
/// Фоновый монитор присутствия: раз в 10 секунд пересчитывает presence всех пользователей
/// с активными сессиями и переводит online → away после away_after_seconds без активности.
/// </summary>
public sealed class PresenceMonitorService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    private readonly IServiceProvider _services;
    private readonly ILogger<PresenceMonitorService> _logger;

    public PresenceMonitorService(IServiceProvider services, ILogger<PresenceMonitorService> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                var sessions = _services.GetRequiredService<SessionService>();
                await sessions.EvaluatePresenceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Ошибка фонового пересчёта присутствия");
            }
        }
    }
}
