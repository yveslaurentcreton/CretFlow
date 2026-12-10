using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;

namespace CretFlow.Connectors.Google.Events;

// The private extended properties that mark CretFlow's own events (REQ-036). Google silently drops a longer key and
// truncates a longer value, which would leave a mirror that CretFlow no longer recognizes, so Validate refuses both.
public static class MirrorTags
{
    public const string FlowKey = "cf.flow";
    public const string SourceKey = "cf.src";
    public const string MarkerKey = "cf.marker";

    public const int MaximumKeyLength = 44;
    public const int MaximumValueLength = 1024;

    public static IReadOnlyDictionary<string, string> ForMirror(Guid flowId, string sourceKey) => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [FlowKey] = FlowValue(flowId),
        [SourceKey] = SourceHash(sourceKey),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static IReadOnlyDictionary<string, string> ForMarker(Guid flowId) => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [FlowKey] = FlowValue(flowId),
        [MarkerKey] = FlowValue(flowId),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static string FlowValue(Guid flowId) => flowId.ToString("D");

    // base32hex in lower case of the SHA-256 of the source key: 52 characters, and never the Graph id itself.
    public static string SourceHash(string sourceKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourceKey);
        return Base32Hex.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(sourceKey)));
    }

    // The privateExtendedProperty filter of ListTaggedAsync for one flow's events, the stop marker included.
    public static string FlowFilter(Guid flowId) => $"{FlowKey}={FlowValue(flowId)}";

    public static void Validate(IReadOnlyDictionary<string, string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        foreach (var (key, value) in tags)
        {
            if (key is not { Length: > 0 and <= MaximumKeyLength } || key.Contains('=', StringComparison.Ordinal))
            {
                throw new ArgumentException($"A tag key has 1 to {MaximumKeyLength} characters and no '='; one has {key.Length}.", nameof(tags));
            }

            if (value is not { Length: <= MaximumValueLength })
            {
                throw new ArgumentException($"A tag value has at most {MaximumValueLength} characters; the one of {key} has {value?.Length ?? 0}.", nameof(tags));
            }
        }
    }
}
