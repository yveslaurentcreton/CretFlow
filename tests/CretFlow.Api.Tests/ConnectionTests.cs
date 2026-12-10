using CretFlow.Api.Connections;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Tests;

public sealed class ConnectionTests
{
    private const string CalendarScope = "synthetic.calendar.read";
    private const string OtherScope = "synthetic.calendar.write";

    private static readonly DateTime Now = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);
    private static readonly AuthorizedAccount Account = new("synthetic-account-1", "alex@example.com");
    private static readonly AuthorizedAccount OtherAccount = new("synthetic-account-2", "robin@example.com");
    private static readonly ProtectedCredential FirstToken = new("protected-refresh-token-1");
    private static readonly ProtectedCredential SecondToken = new("protected-refresh-token-2");
    private static readonly ProtectedCredential Secret = new("protected-client-secret-1");

    [Fact]
    public void Create_MicrosoftWebWithSecret_IsPendingWithTrimmedLabelAndItsDetails()
    {
        // Act
        var connection = MicrosoftWeb("  Contoso  ");

        // Assert
        Assert.Equal(ConnectionState.Pending, connection.State);
        Assert.Equal("Contoso", connection.Label);
        Assert.Equal("CONTOSO", connection.NormalizedLabel);
        Assert.Equal(Secret, connection.ClientSecret);
        Assert.Equal(new DateOnly(2027, 6, 30), connection.SecretExpiresOn);
        Assert.Null(connection.AccountKey);
        Assert.Null(connection.RefreshToken);
        Assert.Equal([CalendarScope], connection.RequiredScopes);
        Assert.Empty(connection.GrantedScopes);
        Assert.False(connection.IsSufficient);
    }

    [Theory]
    [InlineData(ProviderKeys.Microsoft365, RegistrationShape.Web, true, true, nameof(SecretCheck.Accepted))]
    [InlineData(ProviderKeys.Microsoft365, RegistrationShape.Web, true, false, nameof(SecretCheck.Accepted))]
    [InlineData(ProviderKeys.Microsoft365, RegistrationShape.Web, false, false, nameof(SecretCheck.SecretRequired))]
    [InlineData(ProviderKeys.Microsoft365, RegistrationShape.Public, false, false, nameof(SecretCheck.Accepted))]
    [InlineData(ProviderKeys.Microsoft365, RegistrationShape.Public, true, false, nameof(SecretCheck.SecretForbidden))]
    [InlineData(ProviderKeys.Microsoft365, RegistrationShape.Public, false, true, nameof(SecretCheck.ExpiryForbidden))]
    [InlineData(ProviderKeys.Google, null, true, false, nameof(SecretCheck.Accepted))]
    [InlineData(ProviderKeys.Google, null, false, false, nameof(SecretCheck.SecretRequired))]
    [InlineData(ProviderKeys.Google, null, true, true, nameof(SecretCheck.ExpiryForbidden))]
    public void CheckSecret_ProviderShapeSecretAndExpiry_FollowsTheSecretRules(string provider, RegistrationShape? shape, bool hasSecret, bool hasExpiry, string expected)
    {
        // Arrange
        var settings = new ProviderSettings { ClientId = "client-1", Shape = shape, RedirectChoice = RedirectChoice.Public };

        // Act
        var check = Connection.CheckSecret(provider, settings, hasSecret, hasExpiry);

        // Assert
        Assert.Equal(Enum.Parse<SecretCheck>(expected), check);
    }

    [Fact]
    public void Create_MicrosoftPublicWithSecret_Throws()
    {
        // Arrange
        var details = new ConnectionAppDetails(MicrosoftSettings(RegistrationShape.Public), Secret, SecretExpiresOn: null);

        // Act
        var exception = Record.Exception(() => Connection.Create(Guid.NewGuid(), ProviderKeys.Microsoft365, "Contoso", details, [CalendarScope]));

        // Assert
        Assert.IsType<ArgumentException>(exception);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Rename_EmptyLabel_Throws(string label)
    {
        // Arrange
        var connection = MicrosoftWeb();

        // Act
        var exception = Record.Exception(() => connection.Rename(label));

        // Assert
        Assert.IsType<ArgumentException>(exception);
        Assert.Equal("Contoso", connection.Label);
    }

    [Fact]
    public void Rename_LabelOfAHundredAndOneCharacters_Throws()
    {
        // Arrange
        var connection = MicrosoftWeb();

        // Act
        var exception = Record.Exception(() => connection.Rename(new string('a', Connection.LabelMaximumLength + 1)));

        // Assert
        Assert.IsType<ArgumentException>(exception);
    }

    [Fact]
    public void CompleteAuthorization_FromPending_SetsTheAccountAndConnects()
    {
        // Arrange
        var connection = MicrosoftWeb();

        // Act
        var completion = connection.CompleteAuthorization(Grant(Account, FirstToken, CalendarScope), Now);

        // Assert
        Assert.IsType<AuthorizationCompletion.Completed>(completion);
        Assert.Equal(ConnectionState.Connected, connection.State);
        Assert.Equal(Account.Key, connection.AccountKey);
        Assert.Equal(Account.Name, connection.AccountName);
        Assert.Equal(FirstToken, connection.RefreshToken);
        Assert.Equal([CalendarScope], connection.GrantedScopes);
        Assert.Equal(Now, connection.ConsentedAt);
        Assert.True(connection.IsSufficient);
        Assert.Null(connection.Reason);
    }

    [Fact]
    public void CompleteAuthorization_FromConnectedWithAnotherAccount_IsRefusedAndChangesNothing()
    {
        // Arrange
        var connection = Connected();
        var before = Describe(connection);

        // Act
        var completion = connection.CompleteAuthorization(Grant(OtherAccount, SecondToken, CalendarScope), Now.AddDays(1));

        // Assert
        Assert.IsType<AuthorizationCompletion.AccountMismatch>(completion);
        Assert.Equal(before, Describe(connection));
    }

    [Fact]
    public void CompleteAuthorization_FromReauthorizationRequiredWithAnotherAccount_IsRefusedAndChangesNothing()
    {
        // Arrange
        var connection = Connected();
        connection.RequireReauthorization(ReauthorizationReason.GrantRejected, "invalid_grant");
        var before = Describe(connection);

        // Act
        var completion = connection.CompleteAuthorization(Grant(OtherAccount, SecondToken, CalendarScope), Now.AddDays(1));

        // Assert
        Assert.IsType<AuthorizationCompletion.AccountMismatch>(completion);
        Assert.Equal(before, Describe(connection));
        Assert.Equal(ConnectionState.ReauthorizationRequired, connection.State);
        Assert.Equal(FirstToken, connection.RefreshToken);
    }

    [Fact]
    public void CompleteAuthorization_FromReauthorizationRequiredWithTheSameAccount_ConnectsWithTheNewToken()
    {
        // Arrange
        var connection = Connected();
        connection.RequireReauthorization(ReauthorizationReason.GrantRejected, "invalid_grant");

        // Act
        var completion = connection.CompleteAuthorization(Grant(Account, SecondToken, CalendarScope), Now.AddDays(1));

        // Assert
        Assert.IsType<AuthorizationCompletion.Completed>(completion);
        Assert.Equal(ConnectionState.Connected, connection.State);
        Assert.Null(connection.Reason);
        Assert.Null(connection.ProviderCode);
        Assert.Equal(SecondToken, connection.RefreshToken);
        Assert.Equal(Now.AddDays(1), connection.ConsentedAt);
    }

    [Fact]
    public void CompleteAuthorization_WithoutARequiredScope_IsRefusedNamingItAndStaysPending()
    {
        // Arrange
        var connection = MicrosoftWeb();
        var before = Describe(connection);

        // Act
        var completion = connection.CompleteAuthorization(Grant(Account, FirstToken, OtherScope), Now);

        // Assert
        var missing = Assert.IsType<AuthorizationCompletion.ScopesMissing>(completion);
        Assert.Equal([CalendarScope], missing.Scopes);
        Assert.Equal(before, Describe(connection));
        Assert.Equal(ConnectionState.Pending, connection.State);
    }

    [Fact]
    public void CompleteAuthorization_WithReconfiguration_AppliesTheNewDetailsAndScopes()
    {
        // Arrange
        var connection = Connected();
        var newDetails = new ConnectionAppDetails(MicrosoftSettings(RegistrationShape.Public), ClientSecret: null, SecretExpiresOn: null);
        var grant = Grant(Account, SecondToken, OtherScope, new ConnectionReconfiguration(newDetails, new HashSet<string> { OtherScope }));

        // Act
        var completion = connection.CompleteAuthorization(grant, Now.AddDays(1));

        // Assert
        Assert.IsType<AuthorizationCompletion.Completed>(completion);
        Assert.Equal(RegistrationShape.Public, connection.Shape);
        Assert.Null(connection.ClientSecret);
        Assert.Null(connection.SecretExpiresOn);
        Assert.Equal([OtherScope], connection.RequiredScopes);
        Assert.True(connection.IsSufficient);
    }

    [Fact]
    public void CompleteAuthorization_WithReconfigurationButARefusedGrant_KeepsTheOldDetails()
    {
        // Arrange
        var connection = Connected();
        var before = Describe(connection);
        var newDetails = new ConnectionAppDetails(MicrosoftSettings(RegistrationShape.Public), ClientSecret: null, SecretExpiresOn: null);
        var grant = Grant(OtherAccount, SecondToken, CalendarScope, new ConnectionReconfiguration(newDetails, new HashSet<string> { CalendarScope }));

        // Act
        var completion = connection.CompleteAuthorization(grant, Now.AddDays(1));

        // Assert
        Assert.IsType<AuthorizationCompletion.AccountMismatch>(completion);
        Assert.Equal(before, Describe(connection));
    }

    [Fact]
    public void CompleteAuthorization_ReconfigurationThatBreaksTheSecretRules_IsRefusedAndChangesNothing()
    {
        // Arrange
        var connection = Connected();
        var before = Describe(connection);
        var newDetails = new ConnectionAppDetails(MicrosoftSettings(RegistrationShape.Public), Secret, SecretExpiresOn: null);
        var grant = Grant(Account, SecondToken, CalendarScope, new ConnectionReconfiguration(newDetails, new HashSet<string> { CalendarScope }));

        // Act
        var completion = connection.CompleteAuthorization(grant, Now.AddDays(1));

        // Assert
        var refused = Assert.IsType<AuthorizationCompletion.AppDetailsRefused>(completion);
        Assert.Equal(SecretCheck.SecretForbidden, refused.Check);
        Assert.Equal(before, Describe(connection));
    }

    [Fact]
    public void RecordRefresh_WithANewRefreshToken_ReplacesTheStoredOne()
    {
        // Arrange
        var connection = Connected();

        // Act
        var change = connection.RecordRefresh(SecondToken, [CalendarScope, OtherScope], Now.AddHours(1));

        // Assert
        Assert.IsType<ConnectionChange.Applied>(change);
        Assert.Equal(SecondToken, connection.RefreshToken);
        Assert.Equal([CalendarScope, OtherScope], connection.GrantedScopes.Order(StringComparer.Ordinal));
        Assert.Equal(Now.AddHours(1), connection.LastRefreshAt);
        Assert.Equal(ConnectionState.Connected, connection.State);
    }

    [Fact]
    public void RecordRefresh_WithoutANewRefreshTokenOrScopes_KeepsTheStoredOnes()
    {
        // Arrange
        var connection = Connected();

        // Act
        var change = connection.RecordRefresh(newRefreshToken: null, grantedScopes: null, Now.AddHours(1));

        // Assert
        Assert.IsType<ConnectionChange.Applied>(change);
        Assert.Equal(FirstToken, connection.RefreshToken);
        Assert.Equal([CalendarScope], connection.GrantedScopes);
        Assert.Equal(Now.AddHours(1), connection.LastRefreshAt);
    }

    [Fact]
    public void RecordRefresh_WithOrWithoutAGrantExpiry_UpdatesItOrKeepsTheStoredOne()
    {
        // Arrange
        var connection = Connected();
        var expiresAt = Now.AddDays(30);

        // Act
        connection.RecordRefresh(newRefreshToken: null, grantedScopes: null, Now.AddHours(1), expiresAt);
        var afterUpdate = connection.GrantExpiresAt;
        connection.RecordRefresh(newRefreshToken: null, grantedScopes: null, Now.AddHours(2));

        // Assert
        Assert.Equal(expiresAt, afterUpdate);
        Assert.Equal(expiresAt, connection.GrantExpiresAt);
    }

    [Fact]
    public void RecordRefresh_Pending_IsRefusedAndChangesNothing()
    {
        // Arrange
        var connection = MicrosoftWeb();
        var before = Describe(connection);

        // Act
        var change = connection.RecordRefresh(SecondToken, [CalendarScope], Now);

        // Assert
        Assert.IsType<ConnectionChange.Refused>(change);
        Assert.Equal(before, Describe(connection));
    }

    [Fact]
    public void RecordRefresh_ReauthorizationRequired_IsRefusedAndChangesNothing()
    {
        // Arrange
        var connection = Connected();
        connection.RequireReauthorization(ReauthorizationReason.GrantRejected, "invalid_grant");
        var before = Describe(connection);

        // Act
        var change = connection.RecordRefresh(SecondToken, [CalendarScope], Now.AddHours(1));

        // Assert
        Assert.IsType<ConnectionChange.Refused>(change);
        Assert.Equal(before, Describe(connection));
    }

    [Fact]
    public void RequireReauthorization_Connected_KeepsTheStoredValuesAndRecordsReasonAndCode()
    {
        // Arrange
        var connection = Connected();

        // Act
        var change = connection.RequireReauthorization(ReauthorizationReason.ClientRejected, "invalid_client");

        // Assert
        Assert.IsType<ConnectionChange.Applied>(change);
        Assert.Equal(ConnectionState.ReauthorizationRequired, connection.State);
        Assert.Equal(ReauthorizationReason.ClientRejected, connection.Reason);
        Assert.Equal("invalid_client", connection.ProviderCode);
        Assert.Equal(FirstToken, connection.RefreshToken);
        Assert.Equal(Secret, connection.ClientSecret);
    }

    [Fact]
    public void RequireReauthorization_Pending_IsRefusedAndChangesNothing()
    {
        // Arrange
        var connection = MicrosoftWeb();
        var before = Describe(connection);

        // Act
        var change = connection.RequireReauthorization(ReauthorizationReason.KeysMissing, providerCode: null);

        // Assert
        Assert.IsType<ConnectionChange.Refused>(change);
        Assert.Equal(before, Describe(connection));
    }

    [Fact]
    public void RequireReauthorization_AlreadyRequired_IsRefusedAndKeepsTheFirstReason()
    {
        // Arrange
        var connection = Connected();
        connection.RequireReauthorization(ReauthorizationReason.GrantRejected, "invalid_grant");
        var before = Describe(connection);

        // Act
        var change = connection.RequireReauthorization(ReauthorizationReason.KeysMissing, providerCode: null);

        // Assert
        Assert.IsType<ConnectionChange.Refused>(change);
        Assert.Equal(before, Describe(connection));
    }

    [Fact]
    public void RestoreAfterKeysReturned_KeysMissing_ConnectsWithTheStoredValues()
    {
        // Arrange
        var connection = Connected();
        connection.RequireReauthorization(ReauthorizationReason.KeysMissing, providerCode: null);

        // Act
        var change = connection.RestoreAfterKeysReturned();

        // Assert
        Assert.IsType<ConnectionChange.Applied>(change);
        Assert.Equal(ConnectionState.Connected, connection.State);
        Assert.Null(connection.Reason);
        Assert.Equal(FirstToken, connection.RefreshToken);
        Assert.Equal(Now, connection.ConsentedAt);
    }

    [Theory]
    [InlineData(ReauthorizationReason.GrantRejected)]
    [InlineData(ReauthorizationReason.ScopeMissing)]
    [InlineData(ReauthorizationReason.ClientRejected)]
    [InlineData(ReauthorizationReason.PolicyBlocked)]
    public void RestoreAfterKeysReturned_AnotherReason_IsRefusedAndChangesNothing(ReauthorizationReason reason)
    {
        // Arrange
        var connection = Connected();
        connection.RequireReauthorization(reason, "synthetic-provider-code");
        var before = Describe(connection);

        // Act
        var change = connection.RestoreAfterKeysReturned();

        // Assert
        Assert.IsType<ConnectionChange.Refused>(change);
        Assert.Equal(before, Describe(connection));
    }

    [Fact]
    public void RestoreAfterKeysReturned_ConnectedOrPending_IsRefused()
    {
        // Arrange
        var connected = Connected();
        var pending = MicrosoftWeb();

        // Act
        var connectedChange = connected.RestoreAfterKeysReturned();
        var pendingChange = pending.RestoreAfterKeysReturned();

        // Assert
        Assert.IsType<ConnectionChange.Refused>(connectedChange);
        Assert.IsType<ConnectionChange.Refused>(pendingChange);
        Assert.Equal(ConnectionState.Pending, pending.State);
    }

    [Fact]
    public void IsSufficient_GrantedScopesWithoutARequiredOne_IsFalse()
    {
        // Arrange
        var connection = Connected();

        // Act
        connection.RecordRefresh(newRefreshToken: null, grantedScopes: [OtherScope], Now.AddHours(1));

        // Assert
        Assert.False(connection.IsSufficient);
    }

    [Fact]
    public void ReplaceSecret_MicrosoftPublic_IsRefusedAndChangesNothing()
    {
        // Arrange
        var connection = Connection.Create(
            Guid.NewGuid(),
            ProviderKeys.Microsoft365,
            "Contoso",
            new ConnectionAppDetails(MicrosoftSettings(RegistrationShape.Public), ClientSecret: null, SecretExpiresOn: null),
            [CalendarScope]);
        var before = Describe(connection);

        // Act
        var replacement = connection.ReplaceSecret(Secret, expiresOn: null);

        // Assert
        var refused = Assert.IsType<SecretReplacement.Refused>(replacement);
        Assert.Equal(SecretCheck.SecretForbidden, refused.Check);
        Assert.Equal(before, Describe(connection));
    }

    [Fact]
    public void ReplaceSecret_MicrosoftWebThatNeedsReauthorization_ReplacesItAndKeepsTheState()
    {
        // Arrange
        var connection = Connected();
        connection.RequireReauthorization(ReauthorizationReason.ClientRejected, "invalid_client");
        var newSecret = new ProtectedCredential("protected-client-secret-2");

        // Act
        var replacement = connection.ReplaceSecret(newSecret, new DateOnly(2028, 1, 31));

        // Assert
        Assert.IsType<SecretReplacement.Replaced>(replacement);
        Assert.Equal(newSecret, connection.ClientSecret);
        Assert.Equal(new DateOnly(2028, 1, 31), connection.SecretExpiresOn);
        Assert.Equal(ConnectionState.ReauthorizationRequired, connection.State);
        Assert.Equal(ReauthorizationReason.ClientRejected, connection.Reason);
    }

    [Fact]
    public void RecordRefresh_DirectlyAfterTheSecretOfAClientRejectedConnectionWasReplaced_ConnectsItAgain()
    {
        // Arrange
        var connection = Connected();
        connection.RequireReauthorization(ReauthorizationReason.ClientRejected, "AADSTS7000222");
        connection.ReplaceSecret(new ProtectedCredential("protected-client-secret-2"), new DateOnly(2028, 1, 31));

        // Act
        var change = connection.RecordRefresh(SecondToken, [CalendarScope], Now.AddHours(1));

        // Assert
        Assert.IsType<ConnectionChange.Applied>(change);
        Assert.Equal(ConnectionState.Connected, connection.State);
        Assert.Null(connection.Reason);
        Assert.Null(connection.ProviderCode);
        Assert.Equal(SecondToken, connection.RefreshToken);
        Assert.Equal(Now.AddHours(1), connection.LastRefreshAt);
        Assert.False(connection.AwaitsRefreshAfterSecretReplaced);
    }

    [Fact]
    public void RequireReauthorization_DirectlyAfterTheSecretOfAClientRejectedConnectionWasReplaced_KeepsItAsideWithTheNewCode()
    {
        // Arrange
        var connection = Connected();
        connection.RequireReauthorization(ReauthorizationReason.ClientRejected, "AADSTS7000222");
        connection.ReplaceSecret(new ProtectedCredential("protected-client-secret-2"), expiresOn: null);

        // Act
        var change = connection.RequireReauthorization(ReauthorizationReason.ClientRejected, "AADSTS7000215");

        // Assert
        Assert.IsType<ConnectionChange.Applied>(change);
        Assert.Equal(ConnectionState.ReauthorizationRequired, connection.State);
        Assert.Equal(ReauthorizationReason.ClientRejected, connection.Reason);
        Assert.Equal("AADSTS7000215", connection.ProviderCode);
        Assert.False(connection.AwaitsRefreshAfterSecretReplaced);
    }

    [Fact]
    public void RecordRefresh_AfterTheRefreshThatFollowedTheReplacement_IsRefusedAgain()
    {
        // Arrange
        var connection = Connected();
        connection.RequireReauthorization(ReauthorizationReason.ClientRejected, "AADSTS7000222");
        connection.ReplaceSecret(new ProtectedCredential("protected-client-secret-2"), expiresOn: null);
        connection.RequireReauthorization(ReauthorizationReason.ClientRejected, "AADSTS7000215");
        var before = Describe(connection);

        // Act
        var refresh = connection.RecordRefresh(SecondToken, [CalendarScope], Now.AddHours(1));
        var requirement = connection.RequireReauthorization(ReauthorizationReason.GrantRejected, "invalid_grant");

        // Assert
        Assert.IsType<ConnectionChange.Refused>(refresh);
        Assert.IsType<ConnectionChange.Refused>(requirement);
        Assert.Equal(before, Describe(connection));
    }

    [Theory]
    [InlineData(ReauthorizationReason.KeysMissing)]
    [InlineData(ReauthorizationReason.GrantRejected)]
    [InlineData(ReauthorizationReason.ScopeMissing)]
    [InlineData(ReauthorizationReason.PolicyBlocked)]
    public void RecordRefresh_AfterTheSecretWasReplacedForAnotherReason_IsRefusedAndChangesNothing(ReauthorizationReason reason)
    {
        // Arrange
        var connection = Connected();
        connection.RequireReauthorization(reason, "synthetic-provider-code");
        Assert.IsType<SecretReplacement.Replaced>(connection.ReplaceSecret(new ProtectedCredential("protected-client-secret-2"), expiresOn: null));
        var before = Describe(connection);

        // Act
        var refresh = connection.RecordRefresh(SecondToken, [CalendarScope], Now.AddHours(1));
        var requirement = connection.RequireReauthorization(ReauthorizationReason.ClientRejected, "invalid_client");

        // Assert
        Assert.IsType<ConnectionChange.Refused>(refresh);
        Assert.IsType<ConnectionChange.Refused>(requirement);
        Assert.False(connection.AwaitsRefreshAfterSecretReplaced);
        Assert.Equal(before, Describe(connection));
    }

    [Fact]
    public void RecordRefresh_SecretReplacedWhileConnectedThenRejected_IsRefused()
    {
        // Arrange
        var connection = Connected();
        connection.ReplaceSecret(new ProtectedCredential("protected-client-secret-2"), expiresOn: null);
        connection.RequireReauthorization(ReauthorizationReason.ClientRejected, "invalid_client");
        var before = Describe(connection);

        // Act
        var change = connection.RecordRefresh(SecondToken, [CalendarScope], Now.AddHours(1));

        // Assert
        Assert.IsType<ConnectionChange.Refused>(change);
        Assert.Equal(before, Describe(connection));
    }

    [Fact]
    public void RecordRefresh_ClientRejectedWithARefusedReplacement_IsRefused()
    {
        // Arrange
        var connection = Google(CalendarAccess.Created);
        Assert.IsType<AuthorizationCompletion.Completed>(connection.CompleteAuthorization(Grant(Account, FirstToken, CalendarScope), Now));
        connection.RequireReauthorization(ReauthorizationReason.ClientRejected, "invalid_client");
        Assert.IsType<SecretReplacement.Refused>(connection.ReplaceSecret(new ProtectedCredential("protected-client-secret-2"), new DateOnly(2028, 1, 31)));

        // Act
        var change = connection.RecordRefresh(SecondToken, [CalendarScope], Now.AddHours(1));

        // Assert
        Assert.IsType<ConnectionChange.Refused>(change);
        Assert.Equal(ConnectionState.ReauthorizationRequired, connection.State);
    }

    [Theory]
    [InlineData(2027, 5, 30, null)]
    [InlineData(2027, 5, 31, "secretExpiresSoon")]
    [InlineData(2027, 6, 30, "secretExpiresSoon")]
    [InlineData(2027, 7, 1, "secretExpired")]
    public void SecretWarningOn_ByTheUtcDate_WarnsFrom30DaysBeforeTheExpiryDate(int year, int month, int day, string? expected)
    {
        // Arrange
        var connection = MicrosoftWeb();

        // Act
        var warning = connection.SecretWarningOn(new DateOnly(year, month, day));

        // Assert
        Assert.Equal(expected, ConnectionApiValues.Of(warning));
    }

    [Fact]
    public void ReplaceSecret_GoogleWithExpiryDate_IsRefused()
    {
        // Arrange
        var connection = Google(CalendarAccess.Created);

        // Act
        var replacement = connection.ReplaceSecret(new ProtectedCredential("protected-client-secret-2"), new DateOnly(2028, 1, 31));

        // Assert
        var refused = Assert.IsType<SecretReplacement.Refused>(replacement);
        Assert.Equal(SecretCheck.ExpiryForbidden, refused.Check);
        Assert.Equal(Secret, connection.ClientSecret);
    }

    [Fact]
    public void RecordCreatedCalendar_GoogleCreatedAccess_KeepsTheCalendarOnce()
    {
        // Arrange
        var connection = Google(CalendarAccess.Created);

        // Act
        var first = connection.RecordCreatedCalendar("calendar-1", "Contoso");
        var second = connection.RecordCreatedCalendar("calendar-1", "Clients");

        // Assert
        Assert.IsType<ConnectionChange.Applied>(first);
        Assert.IsType<ConnectionChange.Applied>(second);
        var calendar = Assert.Single(connection.Calendars);
        Assert.Equal("Clients", calendar.Name);
    }

    [Fact]
    public void RecordCreatedCalendar_GoogleOwnedAccessOrMicrosoft_IsRefused()
    {
        // Arrange
        var owned = Google(CalendarAccess.Owned);
        var microsoft = MicrosoftWeb();

        // Act
        var ownedChange = owned.RecordCreatedCalendar("calendar-1", "Contoso");
        var microsoftChange = microsoft.RecordCreatedCalendar("calendar-1", "Contoso");

        // Assert
        Assert.IsType<ConnectionChange.Refused>(ownedChange);
        Assert.IsType<ConnectionChange.Refused>(microsoftChange);
        Assert.Empty(owned.Calendars);
        Assert.Empty(microsoft.Calendars);
    }

    [Fact]
    public void ChooseTargetCalendar_GoogleOrMicrosoft_IsKeptOnlyForGoogle()
    {
        // Arrange
        var google = Google(CalendarAccess.Owned);
        var microsoft = MicrosoftWeb();

        // Act
        var googleChange = google.ChooseTargetCalendar("calendar-1", "Clients");
        var microsoftChange = microsoft.ChooseTargetCalendar("calendar-1", "Clients");

        // Assert
        Assert.IsType<ConnectionChange.Applied>(googleChange);
        Assert.Equal("calendar-1", google.TargetCalendarId);
        Assert.Equal("Clients", google.TargetCalendarName);
        Assert.IsType<ConnectionChange.Refused>(microsoftChange);
        Assert.Null(microsoft.TargetCalendarId);
    }

    private static Connection MicrosoftWeb(string label = "Contoso") =>
        Connection.Create(
            Guid.NewGuid(),
            ProviderKeys.Microsoft365,
            label,
            new ConnectionAppDetails(MicrosoftSettings(RegistrationShape.Web), Secret, new DateOnly(2027, 6, 30)),
            [CalendarScope]);

    private static Connection Google(CalendarAccess calendarAccess) =>
        Connection.Create(
            Guid.NewGuid(),
            ProviderKeys.Google,
            "Fabrikam",
            new ConnectionAppDetails(
                new ProviderSettings { ClientId = "client-1", CalendarAccess = calendarAccess, RedirectChoice = RedirectChoice.Localhost },
                Secret,
                SecretExpiresOn: null),
            [CalendarScope]);

    private static Connection Connected()
    {
        var connection = MicrosoftWeb();
        Assert.IsType<AuthorizationCompletion.Completed>(connection.CompleteAuthorization(Grant(Account, FirstToken, CalendarScope), Now));
        return connection;
    }

    private static ProviderSettings MicrosoftSettings(RegistrationShape shape) => new()
    {
        ClientId = "00000000-0000-0000-0000-000000000002",
        TenantId = "00000000-0000-0000-0000-000000000001",
        Shape = shape,
        RedirectChoice = shape == RegistrationShape.Web ? RedirectChoice.Public : RedirectChoice.Localhost,
    };

    private static AuthorizationGrant Grant(AuthorizedAccount account, ProtectedCredential refreshToken, string grantedScope, ConnectionReconfiguration? reconfiguration = null) => new()
    {
        Account = account,
        RefreshToken = refreshToken,
        GrantedScopes = new HashSet<string> { grantedScope },
        Reconfiguration = reconfiguration,
    };

    // Every stored value, so a refused change can be shown to have changed none.
    private static string Describe(Connection connection) => string.Join(
        "|",
        connection.Label,
        connection.Settings,
        connection.ClientSecret?.Value,
        connection.SecretExpiresOn,
        connection.AccountKey,
        connection.AccountName,
        connection.RefreshToken?.Value,
        string.Join(' ', connection.GrantedScopes.Order(StringComparer.Ordinal)),
        string.Join(' ', connection.RequiredScopes.Order(StringComparer.Ordinal)),
        connection.State,
        connection.Reason,
        connection.ProviderCode,
        connection.ConsentedAt,
        connection.LastRefreshAt,
        connection.GrantExpiresAt,
        connection.TargetCalendarId,
        connection.TargetCalendarName,
        connection.Calendars.Count);
}
