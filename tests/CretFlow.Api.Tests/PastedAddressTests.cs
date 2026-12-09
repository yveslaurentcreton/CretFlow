using CretFlow.Api.Connections;

namespace CretFlow.Api.Tests;

// The pasted address as hostile input (S-014): every reading ends in a value or null, never in an exception.
public sealed class PastedAddressTests
{
    private static readonly Uri LocalhostRedirect = new("http://localhost/cretflow/oauth/callback");
    private static readonly Uri PublicRedirect = new("https://cretflow.example.com/oauth/callback");

    public static TheoryData<string> NotAnAddress() =>
    [
        "",
        "   ",
        "hello",
        "localhost/cretflow/oauth/callback?code=a&state=b",
        "localhost:5180/cretflow/oauth/callback?code=a&state=b",
        "/cretflow/oauth/callback?code=a&state=b",
        "ftp://localhost/cretflow/oauth/callback?code=a&state=b",
        "file:///cretflow/oauth/callback?code=a&state=b",
        "javascript:alert(1)",
        "http://",
        "http://[::1/cretflow/oauth/callback",
        "http://localhost:99999/cretflow/oauth/callback?code=a&state=b",
        "http://localhost/cretflow/oauth/callback?code=a\u0000b&state=c",
        "http://localhost/cretflow/oauth/callback?code=a\tb&state=c",
        "http://localhost/cretflow/oauth/callback?code=a\nb&state=c",
        "http://localhost/cretflow/oauth/callback?code=a\u007fb&state=c",
        "http://localhost/cretflow/oauth/callback?code=a\u0085b&state=c",
        "http://localhost/cretflow/oauth/callback?code=" + new string('a', PastedAddress.MaximumLength),
    ];

    [Theory]
    [MemberData(nameof(NotAnAddress))]
    public void Parse_TextThatIsNotAnAbsoluteHttpAddress_IsNull(string text)
    {
        // Act
        var address = PastedAddress.Parse(text);

        // Assert
        Assert.Null(address);
    }

    [Theory]
    [InlineData("http://localhost/cretflow/oauth/callback?code=a&state=b")]
    [InlineData("  http://localhost/cretflow/oauth/callback?code=a&state=b \r\n")]
    [InlineData("http://localhost/cretflow/oauth/callback?code=%zz&state=%")]
    [InlineData("http://localhost/cretflow/oauth/callback?code=a&state=b#fragment")]
    [InlineData("https://cretflow.example.com/oauth/callback?code=a b&state=b")]
    [InlineData("http://localhost/cretflow/oauth/callback?code=\ud800&state=b")]
    public void Parse_AbsoluteHttpAddress_IsTheAddress(string text)
    {
        // Act
        var address = PastedAddress.Parse(text);

        // Assert
        Assert.NotNull(address);
        Assert.StartsWith("http", address.Scheme, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_AddressOfTheMaximumLength_IsTheAddress()
    {
        // Arrange
        const string prefix = "http://localhost/cretflow/oauth/callback?state=b&code=";
        var text = prefix + new string('a', PastedAddress.MaximumLength - prefix.Length);

        // Act
        var address = PastedAddress.Parse(text);

        // Assert
        Assert.NotNull(address);
    }

    [Theory]
    [InlineData("http://localhost/cretflow/oauth/callback?code=a&state=b", true)]
    [InlineData("http://localhost:5180/cretflow/oauth/callback?code=a&state=b", true)]
    [InlineData("http://localhost:1/cretflow/oauth/callback?code=a&state=b", true)]
    [InlineData("http://LOCALHOST/cretflow/oauth/callback?code=a&state=b", true)]
    [InlineData("https://localhost/cretflow/oauth/callback?code=a&state=b", false)]
    [InlineData("http://127.0.0.1/cretflow/oauth/callback?code=a&state=b", false)]
    [InlineData("http://[::1]/cretflow/oauth/callback?code=a&state=b", false)]
    [InlineData("http://localhost/oauth/callback?code=a&state=b", false)]
    [InlineData("http://localhost/cretflow/oauth/callback/?code=a&state=b", false)]
    [InlineData("http://localhost/CRETFLOW/oauth/callback?code=a&state=b", false)]
    [InlineData("http://alex@localhost/cretflow/oauth/callback?code=a&state=b", false)]
    [InlineData("http://localhost.example.com/cretflow/oauth/callback?code=a&state=b", false)]
    [InlineData("http://lоcalhost/cretflow/oauth/callback?code=a&state=b", false)]
    [InlineData("http://xn--lcalhost-9bh/cretflow/oauth/callback?code=a&state=b", false)]
    public void IsAddressOf_LocalhostRedirect_ComparesSchemeHostAndPathButNotThePort(string text, bool expected)
    {
        // Arrange
        var address = PastedAddress.Parse(text)!;

        // Act
        var matches = PastedAddress.IsAddressOf(address, LocalhostRedirect);

        // Assert
        Assert.Equal(expected, matches);
    }

    [Theory]
    [InlineData("https://cretflow.example.com/oauth/callback?code=a&state=b", true)]
    [InlineData("https://CretFlow.Example.com/oauth/callback?code=a&state=b", true)]
    [InlineData("https://cretflow.example.com:443/oauth/callback?code=a&state=b", true)]
    [InlineData("https://cretflow.example.com:8443/oauth/callback?code=a&state=b", false)]
    [InlineData("http://cretflow.example.com/oauth/callback?code=a&state=b", false)]
    [InlineData("https://cretflow.example.org/oauth/callback?code=a&state=b", false)]
    [InlineData("http://localhost/cretflow/oauth/callback?code=a&state=b", false)]
    [InlineData("https://cretflow.example.com/cretflow/oauth/callback?code=a&state=b", false)]
    [InlineData("https://alex@cretflow.example.com/oauth/callback?code=a&state=b", false)]
    [InlineData("https://cretflow.example.com.example.org/oauth/callback?code=a&state=b", false)]
    public void IsAddressOf_PublicRedirect_ComparesSchemeHostPortAndPath(string text, bool expected)
    {
        // Arrange
        var address = PastedAddress.Parse(text)!;

        // Act
        var matches = PastedAddress.IsAddressOf(address, PublicRedirect);

        // Assert
        Assert.Equal(expected, matches);
    }

    [Theory]
    [InlineData("?code=synthetic-code&state=synthetic-state", "synthetic-code", "synthetic-state", null)]
    [InlineData("?code=synthetic-code", "synthetic-code", null, null)]
    [InlineData("?code=synthetic%2Fcode&state=synthetic-state", "synthetic/code", "synthetic-state", null)]
    [InlineData("?code=%zz&state=%", "%zz", "%", null)]
    [InlineData("?code=synthetic-code&state=synthetic-state#state=other", "synthetic-code", "synthetic-state", null)]
    [InlineData("?error=access_denied&error_description=Declined&state=synthetic-state", null, "synthetic-state", "access_denied")]
    [InlineData("?code=synthetic-code&state=synthetic-state&scope=openid&authuser=0&prompt=consent&session_state=x&iss=y", "synthetic-code", "synthetic-state", null)]
    public void ReadAnswer_QueryWithACodeOrAnError_IsTheAnswer(string query, string? code, string? state, string? error)
    {
        // Arrange
        var address = PastedAddress.Parse(LocalhostRedirect.AbsoluteUri + query)!;

        // Act
        var answer = PastedAddress.ReadAnswer(address);

        // Assert
        Assert.NotNull(answer);
        Assert.Equal(code, answer.Code);
        Assert.Equal(state, answer.State);
        Assert.Equal(error, answer.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?state=synthetic-state")]
    [InlineData("?code=&state=synthetic-state")]
    [InlineData("#code=synthetic-code&state=synthetic-state")]
    [InlineData("?code=synthetic-code&code=synthetic-code&state=synthetic-state")]
    [InlineData("?code=synthetic-code&CODE=synthetic-code-2&state=synthetic-state")]
    [InlineData("?code=synthetic-code&state=synthetic-state&state=synthetic-state-2")]
    [InlineData("?code=synthetic-code&state=&state=synthetic-state")]
    [InlineData("?error=access_denied&error=server_error&state=synthetic-state")]
    [InlineData("?error=access_denied&error_description=a&error_description=b&state=synthetic-state")]
    [InlineData("?&&==&=&code")]
    public void ReadAnswer_QueryWithoutASingleCodeOrError_IsNull(string query)
    {
        // Arrange
        var address = PastedAddress.Parse(LocalhostRedirect.AbsoluteUri + query)!;

        // Act
        var answer = PastedAddress.ReadAnswer(address);

        // Assert
        Assert.Null(answer);
    }
}
