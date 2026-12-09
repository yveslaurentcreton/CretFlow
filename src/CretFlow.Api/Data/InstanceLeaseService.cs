namespace CretFlow.Api.Data;

internal sealed class InstanceLeaseService(InstanceLeaseHolder lease, TimeProvider timeProvider) : BackgroundService
{
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly TimeProvider _timeProvider = timeProvider;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await _lease.TakeOrRenewAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await _lease.ReleaseAsync(cancellationToken);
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
