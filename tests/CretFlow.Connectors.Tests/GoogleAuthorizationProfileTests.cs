using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;

namespace CretFlow.Connectors.Tests;

// The Google profile's rules, without mocks: settings, endpoints, redirects, request parameters and the reading of
// token responses (REQ-005, REQ-007, REQ-008, REQ-013 and the rules of the S-010 security review).
public sealed class GoogleAuthorizationProfileTests
{
    private const string ClientId = "client-1.apps.googleusercontent.com";
    private const string OtherClientId = "client-2.apps.googleusercontent.com";
    private const string Subject = "synthetic-subject-1";
    private const string OtherSubject = "synthetic-subject-2";
    private const string Email = "alex@example.com";
    private const string RefreshToken = "synthetic-refresh-token-1";
    private const string AccessToken = "synthetic-access-token-1";
    private const string DefaultIdToken = "the-default-synthetic-id-token";

    private static readonly Uri HttpsPublicUrl = new("https://cretflow.example.com/");
    private static readonly IReadOnlyList<string> CreatedScopes = [GoogleScopes.CalendarAppCreated, "openid", "email"];
    private static readonly IReadOnlyList<string> OwnedScopes = [GoogleScopes.CalendarEventsOwned, GoogleScopes.CalendarListReadOnly, "openid", "email"];

    private readonly GoogleAuthorizationProfile _profile = new();

    [Fact]
    public void ValidateSettings_WebApplicationClientWithSecret_IsValidWithTheClientIdTrimmed()
    {
        // Act
        var validation = _profile.ValidateSettings(Candidate(Settings() with { ClientId = $" {ClientId} " }));

        // Assert
        Assert.Equal(ClientId, Assert.IsType<ProviderSettingsValidation.Valid>(validation).Settings.ClientId);
    }

    [Theory]
    [InlineData("client-1")]
    [InlineData(".apps.googleusercontent.com")]
    [InlineData("client-1.apps.googleusercontent.com.example")]
    [InlineData("client 1.apps.googleusercontent.com")]
    [InlineData("")]
    public void ValidateSettings_ClientIdThatIsNotAGoogleClientId_IsRefusedOnTheClientId(string clientId)
    {
        // Act
        var validation = _profile.ValidateSettings(Candidate(Settings() with { ClientId = clientId }));

        // Assert
        var error = Assert.Single(Assert.IsType<ProviderSettingsValidation.Invalid>(validation).Errors);
        Assert.Equal(ProviderSettingsFields.ClientId, error.Field);
        Assert.Contains(".apps.googleusercontent.com", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateSettings_WithoutSecret_IsRefusedWithOneMessageOnTheSecret()
    {
        // Act
        var validation = _profile.ValidateSettings(Candidate(Settings(), hasSecret: false));

        // Assert
        var error = Assert.Single(Assert.IsType<ProviderSettingsValidation.Invalid>(validation).Errors);
        Assert.Equal(ProviderSettingsFields.Secret, error.Field);
        Assert.Contains("client secret", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateSettings_WithoutCalendarAccess_IsRefusedOnTheCalendarAccess()
    {
        // Act
        var validation = _profile.ValidateSettings(Candidate(Settings() with { CalendarAccess = null }));

        // Assert
        Assert.Equal(ProviderSettingsFields.CalendarAccess, Assert.Single(Assert.IsType<ProviderSettingsValidation.Invalid>(validation).Errors).Field);
    }

    [Theory]
    [InlineData("https://cretflow.home.arpa", "cretflow.home.arpa", "http://localhost/cretflow/oauth/callback")]
    [InlineData("https://192.0.2.1", "IP address", "http://localhost/cretflow/oauth/callback")]
    [InlineData("http://cretflow.example.com", "only for localhost", "http://localhost/cretflow/oauth/callback")]
    public void ValidateSettings_PublicRedirectOnAHostGoogleRefuses_IsRefusedOfferingTheLocalhostRedirect(string publicUrl, string because, string localhostRedirect)
    {
        // Act
        var validation = _profile.ValidateSettings(Candidate(Settings(), publicUrl: new Uri(publicUrl)));
        var localhost = _profile.ValidateSettings(Candidate(Settings() with { RedirectChoice = RedirectChoice.Localhost }, publicUrl: new Uri(publicUrl)));

        // Assert
        var error = Assert.Single(Assert.IsType<ProviderSettingsValidation.Invalid>(validation).Errors);
        Assert.Equal(ProviderSettingsFields.RedirectChoice, error.Field);
        Assert.Contains(because, error.Message, StringComparison.Ordinal);
        Assert.Contains(localhostRedirect, error.Message, StringComparison.Ordinal);
        Assert.IsType<ProviderSettingsValidation.Valid>(localhost);
    }

    [Fact]
    public void GetEndpoints_AnySettings_AreGooglesSignInPageAndTokenEndpoint()
    {
        // Act
        var endpoints = _profile.GetEndpoints(Settings());

        // Assert
        Assert.Equal("https://accounts.google.com/o/oauth2/v2/auth", endpoints.AuthorizationEndpoint.AbsoluteUri);
        Assert.Equal("https://oauth2.googleapis.com/token", endpoints.TokenEndpoint.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://cretflow.example.com/", RedirectChoice.Public, "https://cretflow.example.com/oauth/callback", RedirectCompletion.Automatic)]
    [InlineData("https://cretflow.example.com/cretflow", RedirectChoice.Public, "https://cretflow.example.com/cretflow/oauth/callback", RedirectCompletion.Automatic)]
    [InlineData("https://cretflow.example.com/", RedirectChoice.Localhost, "http://localhost/cretflow/oauth/callback", RedirectCompletion.PasteBack)]
    [InlineData("http://localhost:8080/", RedirectChoice.Localhost, "http://localhost:8080/cretflow/oauth/callback", RedirectCompletion.Automatic)]
    [InlineData("http://localhost:8080/cretflow/", RedirectChoice.Localhost, "http://localhost/cretflow/oauth/callback", RedirectCompletion.PasteBack)]
    public void GetRedirect_EachChoice_RegistersAndSendsTheSameUriWithTheExactPort(string publicUrl, RedirectChoice choice, string expected, RedirectCompletion completion)
    {
        // Act
        var redirect = _profile.GetRedirect(Settings() with { RedirectChoice = choice }, new Uri(publicUrl));

        // Assert
        Assert.Equal(expected, redirect.RegisteredUri.AbsoluteUri);
        Assert.Equal(expected, redirect.RequestUri.AbsoluteUri);
        Assert.Equal(completion, redirect.Completion);
    }

    [Fact]
    public void Scopes_EachCalendarAccess_AreExactlyItsCalendarScopesWithOpenIdAndEmail()
    {
        // Act
        var created = Settings();
        var owned = Settings() with { CalendarAccess = CalendarAccess.Owned };

        // Assert
        Assert.Equal(CreatedScopes, _profile.GetRequestedScopes(created, _profile.GetRequiredScopes(created, CalendarDetail.Basic)));
        Assert.Equal(OwnedScopes, _profile.GetRequestedScopes(owned, _profile.GetRequiredScopes(owned, CalendarDetail.Basic)));
        Assert.Equal([GoogleScopes.CalendarAppCreated, "openid"], _profile.GetRequiredScopes(created, CalendarDetail.Basic).Order(StringComparer.Ordinal));
        Assert.Equal([GoogleScopes.CalendarListReadOnly, GoogleScopes.CalendarEventsOwned, "openid"], _profile.GetRequiredScopes(owned, CalendarDetail.Basic).Order(StringComparer.Ordinal));
        Assert.Empty(_profile.GetTokenParameters(created, CreatedScopes));
        Assert.True(_profile.UsesPkce);
    }

    [Fact]
    public void GetAuthorizationParameters_FirstAuthorizationAndReauthorization_AlwaysAskOfflineAccessWithConsent()
    {
        // Act
        var first = _profile.GetAuthorizationParameters(Settings(), new AuthorizationRequestContext(StoredAccountName: null));
        var again = _profile.GetAuthorizationParameters(Settings(), new AuthorizationRequestContext(Email));

        // Assert
        Assert.Equal([new("access_type", "offline"), new("prompt", "consent")], first);
        Assert.Equal([new("access_type", "offline"), new("prompt", "consent"), new("login_hint", Email)], again);
        Assert.All(first.Concat(again), parameter => Assert.True(parameter.Key is not ("response_mode" or "include_granted_scopes"), parameter.Key));
    }

    [Fact]
    public void ReadTokenResponse_Redemption_ReturnsTheSubjectAsKeyTheEmailAsNameAndEveryGrantedScope()
    {
        // Arrange
        var response = Response(scope: $"openid {GoogleScopes.CalendarAppCreated} {GoogleScopes.UserInfoEmail}", idToken: SyntheticIdToken.Google(Subject, ClientId, Email));

        // Act
        var reading = Read(TokenResponseKind.Redemption, response);

        // Assert
        var accepted = Assert.IsType<TokenResponseReading.Accepted>(reading);
        Assert.Equal(new AuthorizedAccount(Subject, Email), accepted.Account);
        Assert.Equal(CreatedScopes.Order(StringComparer.Ordinal), accepted.GrantedScopes!.Order(StringComparer.Ordinal));
        Assert.Null(accepted.GrantLifetime);
    }

    [Fact]
    public void ReadTokenResponse_SameEmailWithAnotherSubject_IsAnotherAccount()
    {
        // Act
        var first = Read(TokenResponseKind.Redemption, Response(idToken: SyntheticIdToken.Google(Subject, ClientId, Email)));
        var second = Read(TokenResponseKind.Redemption, Response(idToken: SyntheticIdToken.Google(OtherSubject, ClientId, Email)));

        // Assert
        Assert.Equal(Subject, Assert.IsType<TokenResponseReading.Accepted>(first).Account!.Key);
        Assert.Equal(OtherSubject, Assert.IsType<TokenResponseReading.Accepted>(second).Account!.Key);
    }

    [Fact]
    public void ReadTokenResponse_IdTokenWithoutEmail_NamesTheAccountBySubject()
    {
        // Act
        var reading = Read(TokenResponseKind.Redemption, Response(idToken: SyntheticIdToken.Google(Subject, ClientId, email: null)));

        // Assert
        Assert.Equal(new AuthorizedAccount(Subject, Subject), Assert.IsType<TokenResponseReading.Accepted>(reading).Account);
    }

    [Theory]
    [InlineData("https://accounts.google.com")]
    [InlineData("accounts.google.com")]
    public void ReadTokenResponse_EitherGoogleIssuer_IsAccepted(string issuer)
    {
        // Act
        var reading = Read(TokenResponseKind.Redemption, Response(idToken: SyntheticIdToken.Google(Subject, ClientId, Email, issuer)));

        // Assert
        Assert.IsType<TokenResponseReading.Accepted>(reading);
    }

    [Theory]
    [InlineData(OtherClientId, "https://accounts.google.com", Subject, "another client")]
    [InlineData(ClientId, "https://accounts.google.com.example", Subject, "not issued by Google")]
    [InlineData(ClientId, "https://login.microsoftonline.com/common/v2.0", Subject, "not issued by Google")]
    [InlineData(ClientId, "https://accounts.google.com", "", "no account subject")]
    public void ReadTokenResponse_IdTokenOfAnotherClientIssuerOrWithoutSubject_IsARejectedAccount(string audience, string issuer, string subject, string detail)
    {
        // Act
        var reading = Read(TokenResponseKind.Redemption, Response(idToken: SyntheticIdToken.Google(subject, audience, Email, issuer)));

        // Assert
        Assert.Contains(detail, Assert.IsType<TokenResponseReading.AccountRejected>(reading).Detail, StringComparison.Ordinal);
    }

    public static TheoryData<string> MalformedIdTokens() => new()
    {
        "synthetic-not-a-jwt",
        "a.b",
        "a.b.c.d",
        $"header.{new string('!', 20)}.{SyntheticIdToken.Signature}",
        SyntheticIdToken.WithPayload("{\"sub\":\"synthetic-unreadable-value\""),
        SyntheticIdToken.WithPayload("[\"synthetic-unreadable-value\"]"),
        SyntheticIdToken.WithPayload("\"synthetic-unreadable-value\""),
        SyntheticIdToken.WithPayload([0xC3, 0x28, 0xA0, 0xA1]),
        SyntheticIdToken.WithPayload($"{{\"aud\":\"{ClientId}\",\"iss\":\"accounts.google.com\",\"sub\":12345}}"),
        SyntheticIdToken.WithPayload($"{{\"aud\":[\"{ClientId}\"],\"iss\":\"accounts.google.com\",\"sub\":\"synthetic-unreadable-value\"}}"),
        SyntheticIdToken.WithPayload($"{{\"aud\":\"{ClientId}\",\"iss\":\"accounts.google.com\",\"sub\":\"{new string('9', 300)}\"}}"),
        SyntheticIdToken.WithPayload(new string('[', 100_000)),
        SyntheticIdToken.Google(Subject, ClientId, Email) + new string('x', 20_000),
    };

    [Theory]
    [MemberData(nameof(MalformedIdTokens))]
    public void ReadTokenResponse_MalformedIdToken_IsARejectedAccountWithoutQuotingIt(string idToken)
    {
        // Act
        var redemption = Read(TokenResponseKind.Redemption, Response(idToken: idToken));
        var refresh = Read(TokenResponseKind.Refresh, Response(idToken: idToken));

        // Assert
        Assert.All([redemption, refresh], reading =>
        {
            var detail = Assert.IsType<TokenResponseReading.AccountRejected>(reading).Detail;
            Assert.DoesNotContain("synthetic-unreadable-value", detail, StringComparison.Ordinal);
            Assert.DoesNotContain(idToken, detail, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ReadTokenResponse_RefreshWithAnIdToken_ReturnsTheAccount()
    {
        // Act
        var reading = Read(TokenResponseKind.Refresh, Response(refreshToken: null, idToken: SyntheticIdToken.Google(OtherSubject, ClientId, Email)));

        // Assert
        Assert.Equal(OtherSubject, Assert.IsType<TokenResponseReading.Accepted>(reading).Account!.Key);
    }

    [Fact]
    public void ReadTokenResponse_RedemptionWithoutTheCalendarScope_NamesTheMissingPermission()
    {
        // Act
        var created = Read(TokenResponseKind.Redemption, Response(scope: $"openid {GoogleScopes.UserInfoEmail}"));
        var owned = Read(
            TokenResponseKind.Redemption,
            Response(scope: $"openid email {GoogleScopes.CalendarEventsOwned}"),
            Settings() with { CalendarAccess = CalendarAccess.Owned },
            OwnedScopes);

        // Assert
        Assert.Equal("calendar.app.created", Assert.IsType<TokenResponseReading.PermissionMissing>(created).Permission);
        Assert.Equal("calendar.calendarlist.readonly", Assert.IsType<TokenResponseReading.PermissionMissing>(owned).Permission);
    }

    [Fact]
    public void ReadTokenResponse_RedemptionWithoutScopeRefreshTokenOrIdToken_IsRefused()
    {
        // Act
        var withoutScope = Read(TokenResponseKind.Redemption, Response(scope: null));
        var withoutRefreshToken = Read(TokenResponseKind.Redemption, Response(refreshToken: null));
        var withoutIdToken = Read(TokenResponseKind.Redemption, Response(idToken: null));

        // Assert
        Assert.Equal("calendar.app.created", Assert.IsType<TokenResponseReading.PermissionMissing>(withoutScope).Permission);
        Assert.IsType<TokenResponseReading.RefreshTokenMissing>(withoutRefreshToken);
        Assert.Equal("openid", Assert.IsType<TokenResponseReading.PermissionMissing>(withoutIdToken).Permission);
    }

    [Fact]
    public void ReadTokenResponse_RefreshWithoutScopeOrWithoutTheCalendarScope_KeepsTheGrantOrIsAMissingPermission()
    {
        // Act
        var withoutScope = Read(TokenResponseKind.Refresh, Response(scope: null, refreshToken: null, idToken: null));
        var withoutCalendar = Read(TokenResponseKind.Refresh, Response(scope: "openid email", refreshToken: null, idToken: null));

        // Assert
        var kept = Assert.IsType<TokenResponseReading.Accepted>(withoutScope);
        Assert.Null(kept.GrantedScopes);
        Assert.Null(kept.Account);
        Assert.Equal("calendar.app.created", Assert.IsType<TokenResponseReading.PermissionMissing>(withoutCalendar).Permission);
    }

    [Fact]
    public void ReadTokenResponse_RefreshTokenExpiresIn_IsTheGrantLifetime()
    {
        // Act
        var redemption = Read(TokenResponseKind.Redemption, Response(refreshTokenExpiresIn: TimeSpan.FromDays(7)));
        var refresh = Read(TokenResponseKind.Refresh, Response(refreshToken: null, idToken: null, refreshTokenExpiresIn: TimeSpan.FromDays(6)));

        // Assert
        Assert.Equal(TimeSpan.FromDays(7), Assert.IsType<TokenResponseReading.Accepted>(redemption).GrantLifetime);
        Assert.Equal(TimeSpan.FromDays(6), Assert.IsType<TokenResponseReading.Accepted>(refresh).GrantLifetime);
    }

    [Fact]
    public void GetSetupFacts_PublicUrlOnHomeArpa_RefusesThePublicRedirectWithItsCauseAndOffersTheLocalhostOne()
    {
        // Act
        var facts = _profile.GetSetupFacts(new Uri("https://cretflow.home.arpa"));

        // Assert
        Assert.Equal("Web application", facts.ClientType);
        var redirects = facts.Redirects.ToDictionary(redirect => redirect.Choice);
        Assert.False(redirects[RedirectChoice.Public].Allowed);
        // The reason is the cause alone: the panel shows the localhost redirect beside it.
        Assert.Contains("cretflow.home.arpa", redirects[RedirectChoice.Public].NotAllowedReason, StringComparison.Ordinal);
        Assert.DoesNotContain("localhost", redirects[RedirectChoice.Public].NotAllowedReason, StringComparison.Ordinal);
        Assert.True(redirects[RedirectChoice.Localhost].Allowed);
        Assert.Equal("http://localhost/cretflow/oauth/callback", redirects[RedirectChoice.Localhost].RedirectUri.AbsoluteUri);
        Assert.Equal(RedirectCompletion.PasteBack, redirects[RedirectChoice.Localhost].Completion);
        var accesses = facts.CalendarAccesses.ToDictionary(access => access.Access, access => access.Permissions);
        Assert.Equal(CreatedScopes, accesses[CalendarAccess.Created].Select(permission => permission.Scope));
        Assert.Equal(OwnedScopes, accesses[CalendarAccess.Owned].Select(permission => permission.Scope));
        Assert.All(accesses.Values.SelectMany(permissions => permissions), permission => Assert.False(string.IsNullOrWhiteSpace(permission.Meaning)));
    }

    // The wizard's panel lists each scope with its meaning in one short line, as the Microsoft 365 panel does.
    [Fact]
    public void GetSetupFacts_EveryPermission_HasAMeaningOfAtMost60Characters()
    {
        // Act
        var facts = _profile.GetSetupFacts(new Uri("https://cretflow.example.com"));

        // Assert
        Assert.All(facts.CalendarAccesses.SelectMany(access => access.Permissions), permission => Assert.InRange(permission.Meaning.Length, 1, 60));
    }

    private TokenResponseReading Read(TokenResponseKind kind, TokenResponse response, ProviderSettings? settings = null, IReadOnlyList<string>? requestedScopes = null) =>
        _profile.ReadTokenResponse(settings ?? Settings(), new TokenResponseContext(kind, requestedScopes ?? CreatedScopes, response));

    private static TokenResponse Response(
        string? scope = $"openid {GoogleScopes.CalendarAppCreated} {GoogleScopes.UserInfoEmail}",
        string? refreshToken = RefreshToken,
        string? idToken = DefaultIdToken,
        TimeSpan? refreshTokenExpiresIn = null)
    {
        return new TokenResponse
        {
            AccessToken = AccessToken,
            TokenType = "Bearer",
            ExpiresIn = TimeSpan.FromHours(1),
            RefreshToken = refreshToken,
            Scope = scope,
            IdToken = idToken == DefaultIdToken ? SyntheticIdToken.Google(Subject, ClientId, Email) : idToken,
            RefreshTokenExpiresIn = refreshTokenExpiresIn,
        };
    }

    private static ProviderSettings Settings() => new() { ClientId = ClientId, CalendarAccess = CalendarAccess.Created, RedirectChoice = RedirectChoice.Public };

    private static ProviderSettingsCandidate Candidate(ProviderSettings settings, bool hasSecret = true, Uri? publicUrl = null) =>
        new(settings, hasSecret, SecretExpiresOn: null, publicUrl ?? HttpsPublicUrl);
}
