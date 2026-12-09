using CretFlow.Connectors.Google;

namespace CretFlow.Connectors.Tests;

// The host check of the public URL for Google's public redirect (REQ-005, second scenario): https on a host under a
// delegated top-level domain, or localhost.
public sealed class GooglePublicUrlTests
{
    [Theory]
    [InlineData("https://cretflow.example.com")]
    [InlineData("https://cretflow.example.com/cretflow/")]
    [InlineData("https://calendar.contoso.example.org")]
    [InlineData("https://CRETFLOW.EXAMPLE.COM")]
    [InlineData("http://localhost:8080")]
    [InlineData("https://localhost")]
    public void Check_PublicDomainOrLocalhost_IsAccepted(string publicUrl)
    {
        // Act
        var verdict = GooglePublicUrl.Check(new Uri(publicUrl));

        // Assert
        Assert.Equal(GoogleRedirectHost.Accepted, verdict);
    }

    [Theory]
    [InlineData("https://192.0.2.1", GoogleRedirectHost.IpAddress)]
    [InlineData("https://[2001:db8::10]", GoogleRedirectHost.IpAddress)]
    [InlineData("https://cretflow.lan", GoogleRedirectHost.NotAPublicDomain)]
    [InlineData("https://cretflow.local", GoogleRedirectHost.NotAPublicDomain)]
    [InlineData("https://cretflow.internal", GoogleRedirectHost.NotAPublicDomain)]
    [InlineData("https://cretflow.home.arpa", GoogleRedirectHost.NotAPublicDomain)]
    [InlineData("https://10.in-addr.arpa", GoogleRedirectHost.NotAPublicDomain)]
    [InlineData("https://cretflow.contoso.example", GoogleRedirectHost.NotAPublicDomain)]
    [InlineData("https://cretflow", GoogleRedirectHost.NotAPublicDomain)]
    [InlineData("http://cretflow.example.com", GoogleRedirectHost.NotHttps)]
    [InlineData("http://192.0.2.1:8080", GoogleRedirectHost.NotHttps)]
    public void Check_HostGoogleRefuses_IsRefusedWithItsReason(string publicUrl, GoogleRedirectHost expected)
    {
        // Act
        var verdict = GooglePublicUrl.Check(new Uri(publicUrl));

        // Assert
        Assert.Equal(expected, verdict);
    }

    [Fact]
    public void TopLevelDomains_Snapshot_CarriesIanasVersionLineAndTheDelegatedDomains()
    {
        // Act
        var version = GoogleTopLevelDomains.Version;

        // Assert
        Assert.Matches(@"^# Version \d{10}, Last Updated ", version);
        Assert.True(GoogleTopLevelDomains.Count > 1000, $"The snapshot holds {GoogleTopLevelDomains.Count} domains.");
        Assert.All(["com", "ORG", "nl", "xn--p1ai"], domain => Assert.True(GoogleTopLevelDomains.IsDelegated(domain), domain));
        Assert.All(["lan", "local", "internal", "example", "localhost", ""], domain => Assert.False(GoogleTopLevelDomains.IsDelegated(domain), domain));
    }
}
