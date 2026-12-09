namespace CretFlow.Api.Data;

internal sealed class InstanceLease
{
    public const int SingleRowId = 1;

    public int Id { get; private set; }

    public string Holder { get; private set; } = "";

    public DateTime ExpiresAtUtc { get; private set; }
}
