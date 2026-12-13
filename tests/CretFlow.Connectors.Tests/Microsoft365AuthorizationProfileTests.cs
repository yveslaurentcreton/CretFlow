using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Microsoft365;

namespace CretFlow.Connectors.Tests;

// The Microsoft 365 profile's rules, without mocks: settings, endpoints, redirects, request parameters and the
// reading of token responses (REQ-004, REQ-007, REQ-008, REQ-011 and the rules of the S-010 security review).
public sealed class Microsoft365AuthorizationProfileTests
{
    private const string TenantId = "00000000-0000-0000-0000-000000000001";
    private const string OtherTenantId = "00000000-0000-0000-0000-000000000002";
    private const string ClientId = "00000000-0000-0000-0000-00000000000a";
    private const string ObjectId = "00000000-0000-0000-0000-000000000011";
    private const string OtherObjectId = "00000000-0000-0000-0000-000000000012";
    private const string AccountName = "alex@contoso.example";
    private const string RefreshToken = "synthetic-refresh-token-1";
    private const string AccessToken = "synthetic-access-token-1";

    private static readonly Uri HttpsPublicUrl = new("https://cretflow.contoso.example/");
    private static readonly IReadOnlyList<string> DefaultScopes =
        ["offline_access", "openid", "profile", "https://graph.microsoft.com/Calendars.ReadBasic"];

    private readonly Microsoft365AuthorizationProfile _profile = new();

    [Fact]
    public void ValidateSettings_GuidsInUpperCase_AreValidAndStoredInLowerCase()
    {
        // Arrange
        var candidate = Candidate(Settings() with { ClientId = ClientId.ToUpperInvariant(), TenantId = TenantId.ToUpperInvariant() });

        // Act
        var validation = _profile.ValidateSettings(candidate);

        // Assert
        var valid = Assert.IsType<ProviderSettingsValidation.Valid>(validation);
        Assert.Equal(ClientId, valid.Settings.ClientId);
        Assert.Equal(TenantId, valid.Settings.TenantId);
    }

    [Theory]
    [InlineData("common")]
    [InlineData("organizations")]
    [InlineData("consumers")]
    [InlineData("contoso.example")]
    [InlineData("contoso.onmicrosoft.example")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("{00000000-0000-0000-0000-000000000001}")]
    [InlineData("")]
    public void ValidateSettings_TenantThatIsNotATenantGuid_IsRefusedOnTheTenantId(string tenantId)
    {
        // Act
        var validation = _profile.ValidateSettings(Candidate(Settings() with { TenantId = tenantId }));

        // Assert
        var invalid = Assert.IsType<ProviderSettingsValidation.Invalid>(validation);
        var error = Assert.Single(invalid.Errors);
        Assert.Equal(ProviderSettingsFields.TenantId, error.Field);
        Assert.Contains("GUID", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("common")]
    [InlineData("organizations")]
    [InlineData("consumers")]
    [InlineData("contoso.example")]
    [InlineData("00000000-0000-0000-0000-000000000001/../common")]
    public void GetEndpoints_TenantThatIsNotAGuid_BuildsNoEndpoint(string tenantId)
    {
        // Act
        var exception = Record.Exception(() => _profile.GetEndpoints(Settings() with { TenantId = tenantId }));

        // Assert
        Assert.IsType<ArgumentException>(exception);
        Assert.DoesNotContain(tenantId, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("client-1")]
    [InlineData("00000000-0000-0000-0000-00000000000g")]
    [InlineData("")]
    public void ValidateSettings_ClientIdThatIsNotAGuid_IsRefusedOnTheClientId(string clientId)
    {
        // Act
        var validation = _profile.ValidateSettings(Candidate(Settings() with { ClientId = clientId }));

        // Assert
        var invalid = Assert.IsType<ProviderSettingsValidation.Invalid>(validation);
        Assert.Equal(ProviderSettingsFields.ClientId, Assert.Single(invalid.Errors).Field);
    }

    [Fact]
    public void ValidateSettings_WebWithoutSecret_ExplainsThatTheWebPlatformRequiresOne()
    {
        // Act
        var validation = _profile.ValidateSettings(Candidate(Settings(), hasSecret: false));

        // Assert
        var error = Assert.Single(Assert.IsType<ProviderSettingsValidation.Invalid>(validation).Errors);
        Assert.Equal(ProviderSettingsFields.Secret, error.Field);
        Assert.Contains("Web platform requires a client secret", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://cretflow.example.com/", false)]
    [InlineData("http://192.0.2.1:8080/", false)]
    [InlineData("http://localhost:5180/", true)]
    [InlineData("http://localhost/cretflow/", true)]
    [InlineData("https://cretflow.example.com/", true)]
    [InlineData("https://apps.contoso.example/cretflow/", true)]
    public void ValidateSettings_WebWithPublicUrl_IsAllowedOnlyForHttpsOrLocalhost(string publicUrl, bool allowed)
    {
        // Act
        var validation = _profile.ValidateSettings(Candidate(Settings(), publicUrl: new Uri(publicUrl)));

        // Assert
        if (allowed)
        {
            Assert.IsType<ProviderSettingsValidation.Valid>(validation);
            return;
        }

        var error = Assert.Single(Assert.IsType<ProviderSettingsValidation.Invalid>(validation).Errors);
        Assert.Equal(ProviderSettingsFields.Shape, error.Field);
        Assert.Contains("http redirect URI only for localhost", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(RegistrationShape.Web, RedirectChoice.Localhost)]
    [InlineData(RegistrationShape.Public, RedirectChoice.Public)]
    public void ValidateSettings_RedirectChoiceThatDoesNotFollowTheShape_IsRefused(RegistrationShape shape, RedirectChoice redirectChoice)
    {
        // Act
        var validation = _profile.ValidateSettings(Candidate(Settings() with { Shape = shape, RedirectChoice = redirectChoice }, hasSecret: shape is RegistrationShape.Web));

        // Assert
        Assert.Equal(ProviderSettingsFields.RedirectChoice, Assert.Single(Assert.IsType<ProviderSettingsValidation.Invalid>(validation).Errors).Field);
    }

    [Fact]
    public void ValidateSettings_PublicShapeWithoutSecretBehindAnHttpHost_IsValid()
    {
        // Act
        var validation = _profile.ValidateSettings(Candidate(PublicSettings(), hasSecret: false, publicUrl: new Uri("http://cretflow.example.com/")));

        // Assert
        Assert.IsType<ProviderSettingsValidation.Valid>(validation);
    }

    [Fact]
    public void GetEndpoints_ValidSettings_AreBothOnTheTenantsAuthorityAtLoginMicrosoftOnline()
    {
        // Act
        var endpoints = _profile.GetEndpoints(Settings());

        // Assert
        Assert.Equal($"https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/authorize", endpoints.AuthorizationEndpoint.AbsoluteUri);
        Assert.Equal($"https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/token", endpoints.TokenEndpoint.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://cretflow.contoso.example/", "https://cretflow.contoso.example/oauth/callback")]
    [InlineData("https://apps.contoso.example/cretflow/", "https://apps.contoso.example/cretflow/oauth/callback")]
    [InlineData("http://localhost:5180/", "http://localhost:5180/oauth/callback")]
    public void GetRedirect_Web_IsThePublicRedirectAndCompletesByItself(string publicUrl, string expected)
    {
        // Act
        var redirect = _profile.GetRedirect(Settings(), new Uri(publicUrl));

        // Assert
        Assert.Equal(expected, redirect.RegisteredUri.AbsoluteUri);
        Assert.Equal(expected, redirect.RequestUri.AbsoluteUri);
        Assert.Equal(RedirectCompletion.Automatic, redirect.Completion);
    }

    [Theory]
    [InlineData("http://localhost:5180/", "http://localhost:5180/cretflow/oauth/callback", RedirectCompletion.Automatic)]
    [InlineData("http://localhost/", "http://localhost/cretflow/oauth/callback", RedirectCompletion.Automatic)]
    [InlineData("https://cretflow.contoso.example/", "http://localhost/cretflow/oauth/callback", RedirectCompletion.PasteBack)]
    [InlineData("http://localhost:5180/cretflow/", "http://localhost/cretflow/oauth/callback", RedirectCompletion.PasteBack)]
    public void GetRedirect_Public_RegistersTheLocalhostRedirectAndSendsCretFlowsPortWhenLocal(string publicUrl, string requestUri, RedirectCompletion completion)
    {
        // Act
        var redirect = _profile.GetRedirect(PublicSettings(), new Uri(publicUrl));

        // Assert
        Assert.Equal("http://localhost/cretflow/oauth/callback", redirect.RegisteredUri.AbsoluteUri);
        Assert.Equal(requestUri, redirect.RequestUri.AbsoluteUri);
        Assert.Equal(completion, redirect.Completion);
    }

    [Fact]
    public void GetRequestedScopes_NewConnection_AsksForCalendarsReadBasicAndNotCalendarsRead()
    {
        // Act
        var requested = _profile.GetRequestedScopes(Settings(), _profile.GetRequiredScopes(Settings(), CalendarDetail.Basic));

        // Assert
        Assert.Equal(DefaultScopes, requested);
    }

    // Detail level "full": Calendars.Read takes the place of Calendars.ReadBasic, never beside it (S-012, S-027).
    [Fact]
    public void GetRequiredScopes_FullCalendarDetail_RequiresCalendarsReadInPlaceOfCalendarsReadBasic()
    {
        // Act
        var basic = _profile.GetRequiredScopes(Settings(), CalendarDetail.Basic);
        var full = _profile.GetRequiredScopes(Settings(), CalendarDetail.Full);

        // Assert
        Assert.Equal(["https://graph.microsoft.com/Calendars.ReadBasic", "offline_access", "openid"], basic.Order(StringComparer.Ordinal));
        Assert.Equal(["https://graph.microsoft.com/Calendars.Read", "offline_access", "openid"], full.Order(StringComparer.Ordinal));
        Assert.Equal(["offline_access", "openid", "profile", "https://graph.microsoft.com/Calendars.Read"], _profile.GetRequestedScopes(Settings(), full));
    }

    [Theory]
    [InlineData("https://graph.microsoft.com/Calendars.Read")]
    [InlineData("Calendars.Read")]
    public void GetRequestedScopes_CalendarsReadRequired_AsksForCalendarsReadInPlaceOfCalendarsReadBasic(string calendarsRead)
    {
        // Arrange
        var required = new HashSet<string>(StringComparer.Ordinal) { "offline_access", "openid", calendarsRead };

        // Act
        var requested = _profile.GetRequestedScopes(Settings(), required);

        // Assert
        Assert.Equal(["offline_access", "openid", "profile", "https://graph.microsoft.com/Calendars.Read"], requested);
    }

    [Fact]
    public void GetAuthorizationParameters_NewConnection_AsksForTheQueryResponseAndTheAccountPicker()
    {
        // Act
        var parameters = _profile.GetAuthorizationParameters(Settings(), new AuthorizationRequestContext(StoredAccountName: null));

        // Assert
        Assert.Equal([KeyValuePair.Create("response_mode", "query"), KeyValuePair.Create("prompt", "select_account")], parameters);
    }

    [Fact]
    public void GetAuthorizationParameters_Reauthorization_HintsTheStoredAccountAndStaysOnTheQueryResponse()
    {
        // Act
        var parameters = _profile.GetAuthorizationParameters(Settings(), new AuthorizationRequestContext(AccountName));

        // Assert
        Assert.Equal([KeyValuePair.Create("response_mode", "query"), KeyValuePair.Create("login_hint", AccountName)], parameters);
        Assert.DoesNotContain(parameters, parameter => parameter.Value == "form_post");
    }

    [Fact]
    public void GetTokenParameters_ScopesInAnyOrder_SendsTheScopeOfTheAuthorizationRequest()
    {
        // Arrange
        var sorted = DefaultScopes.Order(StringComparer.Ordinal).ToList();

        // Act
        var parameters = _profile.GetTokenParameters(Settings(), sorted);

        // Assert
        Assert.Equal([KeyValuePair.Create("scope", string.Join(' ', DefaultScopes))], parameters);
    }

    [Theory]
    [InlineData("https://graph.microsoft.com/Calendars.ReadBasic https://graph.microsoft.com/User.Read")]
    [InlineData("HTTPS://GRAPH.MICROSOFT.COM/calendars.readbasic")]
    [InlineData("Calendars.ReadBasic")]
    public void ReadTokenResponse_RedemptionWithMicrosoftsScopeForm_ReportsTheGrantedScopesInTheRequestedForm(string scope)
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Redemption(Response(scope)));

        // Assert
        var accepted = Assert.IsType<TokenResponseReading.Accepted>(reading);
        Assert.Equal(["https://graph.microsoft.com/Calendars.ReadBasic", "offline_access", "openid"], accepted.GrantedScopes!.Order(StringComparer.Ordinal));
        Assert.True(_profile.GetRequiredScopes(Settings(), CalendarDetail.Basic).IsSubsetOf(accepted.GrantedScopes!));
    }

    [Fact]
    public void ReadTokenResponse_RedemptionWithoutScope_ReportsTheRequestedScopes()
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Redemption(Response(scope: null)));

        // Assert
        var accepted = Assert.IsType<TokenResponseReading.Accepted>(reading);
        Assert.Equal(DefaultScopes.Order(StringComparer.Ordinal), accepted.GrantedScopes!.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("https://graph.microsoft.com/User.Read")]
    [InlineData("https://graph.microsoft.com/Calendars.Read")]
    [InlineData("https://graph.microsoft.com/Calendars.ReadBasicX")]
    [InlineData("")]
    public void ReadTokenResponse_RedemptionWithoutTheCalendarScope_NamesThePermission(string scope)
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Redemption(Response(scope)));

        // Assert
        Assert.Equal("Calendars.ReadBasic", Assert.IsType<TokenResponseReading.PermissionMissing>(reading).Permission);
    }

    [Fact]
    public void ReadTokenResponse_RedemptionWithoutRefreshToken_NamesOfflineAccess()
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Redemption(Response(refreshToken: null)));

        // Assert
        Assert.Equal("offline_access", Assert.IsType<TokenResponseReading.PermissionMissing>(reading).Permission);
    }

    [Fact]
    public void ReadTokenResponse_RedemptionWithoutIdToken_NamesOpenId()
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Redemption(Response(idToken: "")));

        // Assert
        Assert.Equal("openid", Assert.IsType<TokenResponseReading.PermissionMissing>(reading).Permission);
    }

    [Fact]
    public void ReadTokenResponse_Redemption_TakesTheAccountKeyFromTenantAndObjectIdAndTheNameFromPreferredUsername()
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Redemption(Response()));

        // Assert
        var account = Assert.IsType<TokenResponseReading.Accepted>(reading).Account;
        Assert.Equal(new AuthorizedAccount($"{TenantId}/{ObjectId}", AccountName), account);
    }

    [Fact]
    public void ReadTokenResponse_SameNameWithAnotherObjectId_IsAnotherAccountAndAnotherNameTheSameAccount()
    {
        // Arrange
        var first = IdToken(objectId: ObjectId, preferredUsername: AccountName);
        var sameNameOtherObject = IdToken(objectId: OtherObjectId, preferredUsername: AccountName);
        var sameObjectOtherName = IdToken(objectId: ObjectId, preferredUsername: "robin@contoso.example");

        // Act
        var keys = new[] { first, sameNameOtherObject, sameObjectOtherName }
            .Select(idToken => Assert.IsType<TokenResponseReading.Accepted>(_profile.ReadTokenResponse(Settings(), Redemption(Response(idToken: idToken)))).Account!.Key)
            .ToList();

        // Assert
        Assert.NotEqual(keys[0], keys[1]);
        Assert.Equal(keys[0], keys[2]);
        Assert.All(keys, key => Assert.DoesNotContain("@", key, StringComparison.Ordinal));
    }

    [Fact]
    public void ReadTokenResponse_IdTokenWithoutPreferredUsername_NamesTheAccountByName()
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Redemption(Response(idToken: IdToken(preferredUsername: null, name: "Alex Example"))));

        // Assert
        Assert.Equal("Alex Example", Assert.IsType<TokenResponseReading.Accepted>(reading).Account!.Name);
    }

    [Fact]
    public void ReadTokenResponse_IdTokenOfAnotherTenant_IsRejectedNamingTheTenantThatAnswered()
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Redemption(Response(idToken: IdToken(tenantId: OtherTenantId))));

        // Assert
        var rejected = Assert.IsType<TokenResponseReading.AccountRejected>(reading);
        Assert.Contains(OtherTenantId, rejected.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-00000000000b")]
    [InlineData("api://synthetic-other-application")]
    [InlineData("")]
    public void ReadTokenResponse_IdTokenForAnotherAudience_IsRejected(string audience)
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Redemption(Response(idToken: IdToken(audience: audience))));

        // Assert
        var rejected = Assert.IsType<TokenResponseReading.AccountRejected>(reading);
        Assert.Contains("another application", rejected.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-guid")]
    public void ReadTokenResponse_IdTokenWithoutAnObjectId_IsRejected(string objectId)
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Redemption(Response(idToken: IdToken(objectId: objectId))));

        // Assert
        Assert.IsType<TokenResponseReading.AccountRejected>(reading);
    }

    public static TheoryData<string> MalformedIdTokens() =>
    [
        "synthetic-id-token-without-parts",
        "synthetic.two-parts",
        "synthetic.%%%.synthetic-signature",
        "synthetic.part.part.part",
        SyntheticIdToken.WithPayload("not json"),
        SyntheticIdToken.WithPayload("[\"synthetic\"]"),
        SyntheticIdToken.WithPayload("\"synthetic\""),
        SyntheticIdToken.WithPayload("{\"tid\":1,\"oid\":2,\"aud\":3}"),
        SyntheticIdToken.WithPayload($"{{\"aud\":[\"{ClientId}\"],\"tid\":\"{TenantId}\",\"oid\":\"{ObjectId}\"}}"),
        SyntheticIdToken.WithPayload($"{{\"aud\":\"{ClientId}\",\"tid\":\"{TenantId}\",\"oid\":\"{ObjectId}\""),
        SyntheticIdToken.WithPayload(new string('[', 10_000)),
        SyntheticIdToken.WithPayload([0xC3, 0x28, 0xFF, 0xFE]),
        SyntheticIdToken.WithPayload(new string('a', 40_000)),
    ];

    [Theory]
    [MemberData(nameof(MalformedIdTokens))]
    public void ReadTokenResponse_MalformedIdToken_IsRejectedWithoutThrowingOrQuotingIt(string idToken)
    {
        // Act
        var redemption = _profile.ReadTokenResponse(Settings(), Redemption(Response(idToken: idToken)));
        var refresh = _profile.ReadTokenResponse(Settings(), Refresh(Response(idToken: idToken)));

        // Assert
        foreach (var reading in new[] { redemption, refresh })
        {
            var rejected = Assert.IsType<TokenResponseReading.AccountRejected>(reading);
            foreach (var part in idToken.Split('.').Where(part => part.Length >= 8))
            {
                Assert.DoesNotContain(part, rejected.Detail, StringComparison.Ordinal);
            }

            Assert.DoesNotContain(RefreshToken, $"{reading}", StringComparison.Ordinal);
            Assert.DoesNotContain(AccessToken, $"{reading}", StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ReadTokenResponse_RefreshWithAnIdToken_ReturnsTheAccountSoTheClientCanCheckIt()
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Refresh(Response(idToken: IdToken(objectId: OtherObjectId))));

        // Assert
        Assert.Equal($"{TenantId}/{OtherObjectId}", Assert.IsType<TokenResponseReading.Accepted>(reading).Account!.Key);
    }

    [Fact]
    public void ReadTokenResponse_RefreshWithAnIdTokenOfAnotherTenant_IsRejected()
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Refresh(Response(idToken: IdToken(tenantId: OtherTenantId))));

        // Assert
        Assert.IsType<TokenResponseReading.AccountRejected>(reading);
    }

    [Fact]
    public void ReadTokenResponse_RefreshWithoutScopeIdTokenOrRefreshToken_KeepsTheGrantedScopes()
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Refresh(Response(scope: null, refreshToken: null, idToken: null)));

        // Assert
        var accepted = Assert.IsType<TokenResponseReading.Accepted>(reading);
        Assert.Null(accepted.GrantedScopes);
        Assert.Null(accepted.Account);
    }

    [Fact]
    public void ReadTokenResponse_RefreshWhoseScopeLacksTheCalendarScope_IsAMissingScope()
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Refresh(Response(scope: "https://graph.microsoft.com/User.Read", idToken: null)));

        // Assert
        Assert.Equal("Calendars.ReadBasic", Assert.IsType<TokenResponseReading.PermissionMissing>(reading).Permission);
    }

    [Fact]
    public void ReadTokenResponse_RefreshWithTheCalendarScopeAndNoRefreshToken_KeepsOfflineAccessAndOpenId()
    {
        // Act
        var reading = _profile.ReadTokenResponse(Settings(), Refresh(Response(scope: "https://graph.microsoft.com/Calendars.ReadBasic", refreshToken: null, idToken: null)));

        // Assert
        var accepted = Assert.IsType<TokenResponseReading.Accepted>(reading);
        Assert.True(_profile.GetRequiredScopes(Settings(), CalendarDetail.Basic).IsSubsetOf(accepted.GrantedScopes!));
    }

    [Fact]
    public void GetSetupFacts_HttpsPublicUrl_ListsBothShapesWithTheirRedirectAndPlatformAndThePermissions()
    {
        // Act
        var facts = _profile.GetSetupFacts(HttpsPublicUrl);

        // Assert
        var web = Assert.Single(facts.Shapes, shape => shape.Shape == RegistrationShape.Web);
        Assert.Equal("Web", web.Platform);
        Assert.Equal("https://cretflow.contoso.example/oauth/callback", web.RedirectUri.AbsoluteUri);
        Assert.Equal(RedirectCompletion.Automatic, web.Completion);
        Assert.True(web.Allowed);
        Assert.Null(web.NotAllowedReason);
        var mobile = Assert.Single(facts.Shapes, shape => shape.Shape == RegistrationShape.Public);
        Assert.Equal("Mobile and desktop applications", mobile.Platform);
        Assert.Equal("http://localhost/cretflow/oauth/callback", mobile.RedirectUri.AbsoluteUri);
        Assert.Equal(RedirectCompletion.PasteBack, mobile.Completion);
        Assert.True(mobile.Allowed);
        Assert.Equal(["Calendars.ReadBasic", "offline_access", "openid", "profile"], facts.Permissions.Select(permission => permission.Name));
        Assert.All(facts.Permissions, permission => Assert.InRange(permission.Meaning.Length, 1, 60));
    }

    [Fact]
    public void GetSetupFacts_HttpPublicUrlOnAnotherHost_SaysWhyTheWebShapeIsNotAllowed()
    {
        // Act
        var facts = _profile.GetSetupFacts(new Uri("http://cretflow.example.com/"));

        // Assert
        var web = Assert.Single(facts.Shapes, shape => shape.Shape == RegistrationShape.Web);
        Assert.False(web.Allowed);
        Assert.Contains("only for localhost", web.NotAllowedReason, StringComparison.Ordinal);
        Assert.True(Assert.Single(facts.Shapes, shape => shape.Shape == RegistrationShape.Public).Allowed);
    }

    private static ProviderSettings Settings() => new()
    {
        ClientId = ClientId,
        TenantId = TenantId,
        Shape = RegistrationShape.Web,
        RedirectChoice = RedirectChoice.Public,
    };

    private static ProviderSettings PublicSettings() => Settings() with { Shape = RegistrationShape.Public, RedirectChoice = RedirectChoice.Localhost };

    private static ProviderSettingsCandidate Candidate(ProviderSettings settings, bool hasSecret = true, Uri? publicUrl = null) =>
        new(settings, hasSecret, SecretExpiresOn: null, publicUrl ?? HttpsPublicUrl);

    private static string IdToken(string tenantId = TenantId, string objectId = ObjectId, string audience = ClientId, string? preferredUsername = AccountName, string? name = null) =>
        SyntheticIdToken.Microsoft(tenantId, objectId, audience, preferredUsername, name);

    private static TokenResponse Response(string? scope = "https://graph.microsoft.com/Calendars.ReadBasic", string? refreshToken = RefreshToken, string? idToken = "default") => new()
    {
        AccessToken = AccessToken,
        RefreshToken = refreshToken,
        Scope = scope,
        IdToken = idToken == "default" ? IdToken() : idToken,
    };

    private static TokenResponseContext Redemption(TokenResponse response) => new(TokenResponseKind.Redemption, DefaultScopes, response);

    private static TokenResponseContext Refresh(TokenResponse response) => new(TokenResponseKind.Refresh, DefaultScopes, response);
}
