using System.Net;

namespace CretFlow.Connectors.Google;

// Whether Google accepts CretFlow's public URL in a redirect URI of a Web application client. Google's rule is "a
// top-level domain on the public suffix list", or localhost; every delegated top-level domain is on that list, while
// .lan, .local, .internal, .home.arpa and .example are not delegated or are excluded.
public static class GooglePublicUrl
{
    public static GoogleRedirectHost Check(Uri publicUrl)
    {
        var host = publicUrl.IdnHost;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return GoogleRedirectHost.Accepted;
        }

        if (publicUrl.Scheme != Uri.UriSchemeHttps)
        {
            return GoogleRedirectHost.NotHttps;
        }

        if (publicUrl.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 || IPAddress.TryParse(host, out _))
        {
            return GoogleRedirectHost.IpAddress;
        }

        var labels = host.Split('.');
        if (labels.Length < 2 || labels.Any(label => label.Length == 0))
        {
            return GoogleRedirectHost.NotAPublicDomain;
        }

        var topLevelDomain = labels[^1];
        return !string.Equals(topLevelDomain, "arpa", StringComparison.OrdinalIgnoreCase) && GoogleTopLevelDomains.IsDelegated(topLevelDomain)
            ? GoogleRedirectHost.Accepted
            : GoogleRedirectHost.NotAPublicDomain;
    }
}

public enum GoogleRedirectHost
{
    Accepted,

    // Google accepts http only for localhost.
    NotHttps,

    IpAddress,

    // A single label, a reverse-lookup domain under .arpa, or a top-level domain that is not delegated.
    NotAPublicDomain,
}
