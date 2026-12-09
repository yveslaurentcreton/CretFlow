namespace CretFlow.Connectors.Authorization;

public static class ProviderKeys
{
    public const string Microsoft365 = "microsoft365";
    public const string Google = "google";

    public static IReadOnlyList<string> All { get; } = [Microsoft365, Google];
}
