using System.Diagnostics.CodeAnalysis;

namespace CretFlow.Connectors.Microsoft365.Graph;

// A next or delta link exactly as Graph sent it. Value is the one way to read it: the string a caller stores, and gives
// back through TryCreate to follow the link later. The link is opaque sync state and its token a credential of the
// round, so ToString never shows it.
public sealed class GraphLink : IEquatable<GraphLink>
{
    private GraphLink(string value, Uri address)
    {
        Value = value;
        Address = address;
    }

    // The address as Graph sent it, character for character.
    public string Value { get; }

    // The address the request is sent to; its path and query are kept as they are in Value.
    internal Uri Address { get; }

    // False for anything but an absolute http or https address. Whether the client follows the link is decided when
    // it is followed (GraphCalendarApi.IsGraphLink).
    public static bool TryCreate(string? value, [NotNullWhen(true)] out GraphLink? link)
    {
        link = null;
        if (value is null
            || !Uri.TryCreate(value, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }, out var address)
            || !address.IsAbsoluteUri
            || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp))
        {
            return false;
        }

        link = new GraphLink(value, address);
        return true;
    }

    public bool Equals(GraphLink? other) => other is not null && string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as GraphLink);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    public override string ToString() => nameof(GraphLink);
}
