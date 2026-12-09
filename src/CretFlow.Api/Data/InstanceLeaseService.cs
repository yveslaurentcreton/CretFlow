namespace CretFlow.Api.Data;

// The host may stop its hosted services more than once and from two callers at the same time: the code that waits
// for shutdown stops the host and then disposes it, while whoever asked for the stop (a test host, for example)
// stops it as well. Every caller therefore waits for the one stop, so the host cannot be disposed while the lease
// is still being released.
internal sealed class InstanceLeaseService(InstanceLeaseHolder lease, TimeProvider timeProvider) : BackgroundService
{
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _stopStarted;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await _lease.TakeOrRenewAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _stopStarted, 1) == 0)
        {
            try
            {
                // The renewal loop ends first, then the lease is released.
                await base.StopAsync(cancellationToken);
                await _lease.ReleaseAsync(cancellationToken);
            }
            finally
            {
                _stopped.TrySetResult();
            }
        }

        await _stopped.Task.WaitAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(InstanceLeaseHolder.RenewalInterval, _timeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await _lease.TakeOrRenewAsync(stoppingToken);
        }
    }
}
