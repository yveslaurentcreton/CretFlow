namespace CretFlow.Api.Access;

internal sealed class GetSetupStatus(OwnerUserManager userManager)
{
    private readonly OwnerUserManager _userManager = userManager;

    public async Task<SetupStatus> ExecuteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await _userManager.FindOwnerAsync() is null ? SetupStatus.Open : SetupStatus.Done;
    }
}

internal enum SetupStatus
{
    Open,
    Done,
}
