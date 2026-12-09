namespace CretFlow.Api;

// A hosted service that works on a timer. Since .NET 10 the host runs all of ExecuteAsync on the thread pool, so the
// start can complete before ExecuteAsync has begun. The timer is therefore created in StartAsync: once the start has
// completed, the schedule runs from that moment, whenever ExecuteAsync gets a thread and whichever clock drives it.
internal abstract class PeriodicBackgroundService(TimeSpan period, TimeProvider timeProvider) : BackgroundService
{
    private readonly TimeSpan _period = period;
    private readonly TimeProvider _timeProvider = timeProvider;
    private PeriodicTimer? _timer;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        _timer = new PeriodicTimer(_period, _timeProvider);
        await base.StartAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _timer?.Dispose();
        base.Dispose();
    }

    // Runs once after the start, before the first tick.
    protected virtual Task OnStartedAsync(CancellationToken stoppingToken) => Task.CompletedTask;

    protected abstract Task OnTickAsync(CancellationToken stoppingToken);

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var timer = _timer ?? throw new InvalidOperationException("The timer is created when the service starts.");
        await OnStartedAsync(stoppingToken);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await OnTickAsync(stoppingToken);
        }
    }
}
