using CretFlow.Api.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests;

public sealed class MigrateCommandTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task RunAsync_PendingMigrations_BacksUpAndApplies()
    {
        // Arrange
        SqliteFile.Execute(_directory.DatabasePath, "CREATE TABLE EarlierBuild (Value TEXT);");
        await using var app = BuildApplication();
        using var output = new StringWriter();

        // Act
        var exitCode = await Command(app).RunAsync([], new StringReader(""), output, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Single(_directory.Backups("pre-migration"));
        Assert.True(SqliteFile.HasTable(_directory.DatabasePath, "InstanceLease"));
    }

    [Fact]
    public async Task RunAsync_ReleaseLockConfirmed_RemovesTheLock()
    {
        // Arrange
        await using var app = BuildApplication();
        await CreateAbandonedLockAsync(app);
        using var output = new StringWriter();

        // Act
        var exitCode = await Command(app).RunAsync(["--release-lock"], new StringReader("yes\n"), output, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Contains("Type yes to remove the lock", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0L, SqliteFile.Scalar(_directory.DatabasePath, """SELECT COUNT(*) FROM "__EFMigrationsLock" """));
    }

    [Fact]
    public async Task RunAsync_ReleaseLockNotConfirmed_KeepsTheLock()
    {
        // Arrange
        await using var app = BuildApplication();
        await CreateAbandonedLockAsync(app);
        using var output = new StringWriter();

        // Act
        var exitCode = await Command(app).RunAsync(["--release-lock"], new StringReader("no\n"), output, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, """SELECT COUNT(*) FROM "__EFMigrationsLock" """));
    }

    private WebApplication BuildApplication()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CRETFLOW_DATA_DIR"] = _directory.DataDirectory,
            ["CRETFLOW_KEYS_DIR"] = _directory.KeysDirectory,
        });
        builder.AddCretFlow();
        return builder.Build();
    }

    private static MigrateCommand Command(WebApplication app) => app.Services.GetRequiredService<MigrateCommand>();

    private async Task CreateAbandonedLockAsync(WebApplication app)
    {
        await Command(app).RunAsync([], new StringReader(""), TextWriter.Null, TestContext.Current.CancellationToken);
        SqliteFile.Execute(_directory.DatabasePath, """INSERT INTO "__EFMigrationsLock" ("Id", "Timestamp") VALUES (1, '2026-12-09 10:00:00+00:00')""");
    }
}
