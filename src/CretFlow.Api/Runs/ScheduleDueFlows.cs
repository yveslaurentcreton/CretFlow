using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Runs;

// One check for due flows: while this instance holds the instance lease (REQ-044), every active flow whose next due time
// has passed, or that has none yet because it never ran, is handed to the run slots, the longest due first. A flow
// whose run is still under way, or ended after this check read the due times, stays as it is until the next check; so
// does every flow once the slots are full. A due time that passed during a downtime is one due run, however many intervals it missed (REQ-043).
internal sealed class ScheduleDueFlows(CretFlowDbContext database, InstanceLeaseHolder lease, RunSlots slots, TimeProvider timeProvider)
{
    private readonly CretFlowDbContext _database = database;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly RunSlots _slots = slots;
    private readonly TimeProvider _timeProvider = timeProvider;

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        if (!_lease.IsHeld)
        {
            return;
        }

        // Taken before the read: a run that ends after it may have moved the due time this read still sees.
        var mark = _slots.Mark();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var due = await _database.Flows.AsNoTracking()
            .Where(flow => flow.State == FlowState.Active && (flow.NextDueAt == null || flow.NextDueAt <= now))
            .OrderBy(flow => flow.NextDueAt)
            .Select(flow => flow.Id)
            .ToListAsync(cancellationToken);
        foreach (var flowId in due)
        {
            if (_slots.TryStart(flowId, RunReason.Schedule, mark) is RunSlotStart.NoFreeSlot or RunSlotStart.Stopping)
            {
                return;
            }
        }
    }
}
