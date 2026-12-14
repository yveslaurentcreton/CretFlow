using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// Asks the token source for the trigger's connection and then the action's before anything is read (REQ-010, S-046).
// A connection that needs re-authorization, or is not connected, stops the run for its side without a provider
// request, which pauses the flow (sourceReauthorization, targetReauthorization); the connection's own attention item
// is the only one. A token that is temporarily unavailable fails the run with the cursor unchanged, and the flow stays
// active, due at its next interval. A node without a connection asks for nothing. The token issued here is the one the
// nodes then get from the token source.
internal sealed class ConnectionsStep(IAccessTokenSource tokens) : IRunStep
{
    // The note of a run that got no token for one of its connections.
    public const string TokenUnavailable = "token.unavailable";

    private readonly IAccessTokenSource _tokens = tokens;

    public async Task RunAsync(RunState run, CancellationToken cancellationToken)
    {
        var chain = run.Chain!;
        foreach (var (node, stop) in new[] { (chain.Trigger, StopReason.SourceReauthorization), (chain.Action, StopReason.TargetReauthorization) })
        {
            if (node.ConnectionId == Guid.Empty)
            {
                continue;
            }

            AccessTokenResult result;
            try
            {
                result = await _tokens.GetAccessTokenAsync(node.ConnectionId, run.Stopping);
            }
            catch (OperationCanceledException) when (run.Stopping.IsCancellationRequested)
            {
                run.Interrupt();
                return;
            }

            switch (result)
            {
                case AccessTokenResult.Issued:
                    continue;
                case AccessTokenResult.ReauthorizationRequired or AccessTokenResult.NotConnected:
                    run.Tally(node.Id).Reached = true;
                    run.Stop(stop, node.Id);
                    return;
                case AccessTokenResult.TemporarilyUnavailable:
                    run.Fail(TokenUnavailable);
                    return;
                default:
                    throw new InvalidOperationException($"The token source answered {result.GetType().Name}, which the run does not know.");
            }
        }
    }
}
