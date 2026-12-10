using CretFlow.Api.Connections;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Tests;

public sealed class PendingAuthorizationTests
{
    private const string State = "synthetic-state-1";
    private const string BrowserBinding = "synthetic-browser-binding-1";

    private static readonly DateTime Now = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Start_PlainStateAndBinding_StoresOnlyTheirHashesWithATenMinuteExpiry()
    {
        // Act
        var pending = Start();

        // Assert
        Assert.Equal(PendingAuthorization.Hash(State), pending.StateHash);
        Assert.Equal(64, pending.StateHash.Length);
        Assert.NotEqual(State, pending.StateHash);
        Assert.NotEqual(BrowserBinding, pending.BrowserBindingHash);
        Assert.Equal(Now.AddMinutes(10), pending.ExpiresAt);
        Assert.Equal(PendingAuthorizationStatus.Pending, pending.StatusAt(Now));
        Assert.Null(pending.Reconfiguration);
    }

    [Fact]
    public void IsBoundTo_TheSameOrAnotherBrowser_MatchesOnlyTheSame()
    {
        // Arrange
        var pending = Start();

        // Act
        var same = pending.IsBoundTo(BrowserBinding);
        var other = pending.IsBoundTo("synthetic-browser-binding-2");

        // Assert
        Assert.True(same);
        Assert.False(other);
    }

    [Fact]
    public void Use_Twice_IsRefusedTheSecondTime()
    {
        // Arrange
        var pending = Start();

        // Act
        var first = pending.Use(Now.AddMinutes(1));
        var second = pending.Use(Now.AddMinutes(2));

        // Assert
        Assert.IsType<PendingAuthorizationUse.Used>(first);
        Assert.IsType<PendingAuthorizationUse.AlreadyUsed>(second);
        Assert.Equal(Now.AddMinutes(1), pending.UsedAt);
    }

    [Fact]
    public void Use_AfterTenMinutes_IsRefusedAsExpired()
    {
        // Arrange
        var pending = Start();

        // Act
        var use = pending.Use(Now.AddMinutes(10));

        // Assert
        Assert.IsType<PendingAuthorizationUse.Expired>(use);
        Assert.Null(pending.UsedAt);
        Assert.Equal(PendingAuthorizationStatus.Expired, pending.StatusAt(Now.AddMinutes(10)));
    }

    [Fact]
    public void FailAtProvider_AfterUse_RecordsTheProviderErrorOnce()
    {
        // Arrange
        var pending = Start();
        pending.Use(Now.AddMinutes(1));

        // Act
        pending.FailAtProvider(new ProviderError("access_denied", "The owner declined the consent.", [65004]), "AADSTS65004", ProviderErrorStage.Redirect);
        var again = Record.Exception(pending.Complete);

        // Assert
        Assert.Equal(PendingAuthorizationStatus.Failed, pending.StatusAt(Now.AddMinutes(20)));
        Assert.Equal(AuthorizationFailureReason.ProviderError, pending.FailureReason);
        Assert.Equal("AADSTS65004", pending.ProviderCode);
        Assert.Equal("access_denied", pending.OAuthError);
        Assert.Equal([65004L], pending.ProviderErrorCodes);
        Assert.Equal("The owner declined the consent.", pending.ProviderDescription);
        Assert.IsType<InvalidOperationException>(again);
    }

    [Fact]
    public void Refuse_AfterUse_RecordsCretFlowsReasonWithoutAProviderCode()
    {
        // Arrange
        var pending = Start();
        pending.Use(Now.AddMinutes(1));

        // Act
        pending.Refuse(AuthorizationFailureReason.ScopeMissing, "synthetic.calendar.read");

        // Assert
        Assert.Equal(PendingAuthorizationStatus.Failed, pending.StatusAt(Now.AddMinutes(2)));
        Assert.Equal(AuthorizationFailureReason.ScopeMissing, pending.FailureReason);
        Assert.Equal("synthetic.calendar.read", pending.FailureDetail);
        Assert.Null(pending.ProviderCode);
    }

    [Fact]
    public void Refuse_WithoutUse_Throws()
    {
        // Arrange
        var pending = Start();

        // Act
        var exception = Record.Exception(() => pending.Refuse(AuthorizationFailureReason.ProviderUnavailable, detail: null));

        // Assert
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Null(pending.FailureReason);
    }

    [Fact]
    public void StatusAt_UsedWithoutOutcome_IsPendingWithinItsLifetimeAndFailedAfter()
    {
        // Arrange
        var pending = Start();

        // Act
        pending.Use(Now.AddMinutes(9));

        // Assert
        Assert.Equal(PendingAuthorizationStatus.Pending, pending.StatusAt(Now.AddMinutes(10).AddTicks(-1)));
        Assert.Equal(PendingAuthorizationStatus.Failed, pending.StatusAt(Now.AddMinutes(10)));
    }

    [Fact]
    public void Complete_WithoutUse_Throws()
    {
        // Arrange
        var pending = Start();

        // Act
        var exception = Record.Exception(pending.Complete);

        // Assert
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(PendingAuthorizationStatus.Pending, pending.StatusAt(Now));
    }

    private static PendingAuthorization Start() => PendingAuthorization.Start(
        new PendingAuthorizationStart
        {
            Id = Guid.NewGuid(),
            ConnectionId = Guid.NewGuid(),
            State = State,
            BrowserBinding = BrowserBinding,
            PkceVerifier = new ProtectedCredential("protected-pkce-verifier-1"),
            RedirectUri = new Uri("https://cretflow.contoso.example/oauth/callback"),
            RequestedScopes = ["synthetic.calendar.read", "openid"],
        },
        Now);
}
