using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests;

// The attention item's rules, without mocks, and the index that backs "one condition is one item" (REQ-048).
public sealed class AttentionItemTests : IDisposable
{
    private static readonly DateTime FirstSeen = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);
    private static readonly AttentionSubject Subject = AttentionSubject.Connection(new Guid("00000000-0000-0000-0000-000000000021"));
    private static readonly AttentionDetails GrantRejected = new() { Reason = "grantRejected", ProviderCode = "invalid_grant", Action = AttentionActions.Reauthorize };

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Open_NewCondition_IsOpenAndFirstAndLastSeenNow()
    {
        // Act
        var item = AttentionItem.Open(AttentionKinds.ConnectionReauthorizationRequired, Subject, GrantRejected, FirstSeen);

        // Assert
        Assert.True(item.IsOpen);
        Assert.Equal(Subject, item.Subject);
        Assert.Equal(FirstSeen, item.FirstSeenAt);
        Assert.Equal(FirstSeen, item.LastSeenAt);
        Assert.Null(item.ResolvedAt);
        Assert.Equal(GrantRejected, item.Details);
    }

    [Fact]
    public void SeeAgain_OpenItem_MovesLastSeenAndReplacesTheDetailsButNotFirstSeen()
    {
        // Arrange
        var item = AttentionItem.Open(AttentionKinds.ConnectionReauthorizationRequired, Subject, GrantRejected, FirstSeen);
        var policyBlocked = new AttentionDetails { Reason = "policyBlocked", ProviderCode = "admin_policy_enforced" };

        // Act
        var seen = item.SeeAgain(policyBlocked, FirstSeen.AddHours(2));
        var seenWithoutDetails = item.SeeAgain(details: null, FirstSeen.AddHours(3));
        var seenEarlier = item.SeeAgain(details: null, FirstSeen.AddHours(1));

        // Assert
        Assert.True(seen && seenWithoutDetails && seenEarlier);
        Assert.Equal(FirstSeen, item.FirstSeenAt);
        Assert.Equal(FirstSeen.AddHours(3), item.LastSeenAt);
        Assert.Equal(policyBlocked, item.Details);
    }

    [Fact]
    public void ResolveAndSeeAgain_ResolvedItem_AreRefusedAndChangeNothing()
    {
        // Arrange
        var item = AttentionItem.Open(AttentionKinds.ConnectionReauthorizationRequired, Subject, GrantRejected, FirstSeen);
        Assert.True(item.Resolve(FirstSeen.AddHours(1)));

        // Act
        var resolvedAgain = item.Resolve(FirstSeen.AddHours(2));
        var seenAgain = item.SeeAgain(new AttentionDetails { Reason = "keysMissing" }, FirstSeen.AddHours(2));

        // Assert
        Assert.False(resolvedAgain);
        Assert.False(seenAgain);
        Assert.False(item.IsOpen);
        Assert.Equal(FirstSeen.AddHours(1), item.ResolvedAt);
        Assert.Equal(FirstSeen, item.LastSeenAt);
        Assert.Equal(GrantRejected, item.Details);
    }

    [Fact]
    public async Task RaiseAsync_SameConditionTwiceInOneUnitOfWorkAndAfterASave_KeepsOneOpenItem()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();

        // Act
        await using (var scope = application.Services.CreateAsyncScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<AttentionItems>();
            await items.RaiseAsync(AttentionKinds.ConnectionReauthorizationRequired, Subject, GrantRejected, FirstSeen, TestContext.Current.CancellationToken);
            await items.RaiseAsync(AttentionKinds.ConnectionReauthorizationRequired, Subject, GrantRejected, FirstSeen.AddMinutes(1), TestContext.Current.CancellationToken);
            await items.RaiseAsync(AttentionKinds.ConnectionSecretExpiresSoon, Subject, AttentionDetails.None, FirstSeen, TestContext.Current.CancellationToken);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var scope = application.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AttentionItems>()
                .RaiseAsync(AttentionKinds.ConnectionReauthorizationRequired, Subject, GrantRejected, FirstSeen.AddMinutes(5), TestContext.Current.CancellationToken);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Assert
        Assert.Equal(2L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM AttentionItems"));
        Assert.Equal(
            FirstSeen.AddMinutes(5),
            DateTime.SpecifyKind(DateTime.Parse((string)SqliteFile.Scalar(_directory.DatabasePath, $"SELECT LastSeenAt FROM AttentionItems WHERE Kind = '{AttentionKinds.ConnectionReauthorizationRequired}'")!, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc));
    }

    [Fact]
    public async Task Database_SecondOpenItemForTheSameCondition_IsRefusedWhileAResolvedOneIsAllowed()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        var resolved = AttentionItem.Open(AttentionKinds.ConnectionReauthorizationRequired, Subject, GrantRejected, FirstSeen);
        resolved.Resolve(FirstSeen.AddHours(1));
        await SaveAsync(application, resolved);
        await SaveAsync(application, AttentionItem.Open(AttentionKinds.ConnectionReauthorizationRequired, Subject, GrantRejected, FirstSeen.AddHours(2)));

        // Act
        var exception = await Record.ExceptionAsync(() => SaveAsync(
            application,
            AttentionItem.Open(AttentionKinds.ConnectionReauthorizationRequired, Subject, GrantRejected, FirstSeen.AddHours(3))));

        // Assert
        Assert.IsType<DbUpdateException>(exception);
        Assert.Equal(2L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM AttentionItems"));
    }

    private static async Task SaveAsync(CretFlowApplication application, AttentionItem item)
    {
        await using var scope = application.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IAttentionItemRepository>().Add(item);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
