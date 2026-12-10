using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace CretFlow.Connectors.Google.Events;

// The Google event id of a mirror (REQ-040). Frozen: an id that changed between releases would duplicate every mirror
// on the owner's calendar, so MirrorEventIdTests holds a fixed list of inputs with their ids.
public static class MirrorEventId
{
    public const int Length = 52;

    // Google's rule for an id a client chooses.
    private const int MinimumEventIdLength = 5;
    private const int MaximumEventIdLength = 1024;

    // base32hex in lower case of the SHA-256 of the three parts joined by a line feed, which cannot occur in a GUID, a
    // Graph id or a number.
    public static string For(Guid flowId, string sourceKey, int generation)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourceKey);
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        if (sourceKey.Contains('\n', StringComparison.Ordinal))
        {
            throw new ArgumentException("A source key holds no line feed.", nameof(sourceKey));
        }

        var input = string.Create(CultureInfo.InvariantCulture, $"{flowId:D}\n{sourceKey}\n{generation}");
        return Base32Hex.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    public static bool IsValidEventId(string? eventId) =>
        eventId is { Length: >= MinimumEventIdLength and <= MaximumEventIdLength } && !eventId.AsSpan().ContainsAnyExcept(Base32Hex.Characters);
}
