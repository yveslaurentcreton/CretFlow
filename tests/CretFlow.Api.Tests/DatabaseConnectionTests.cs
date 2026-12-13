using System.Text.RegularExpressions;
using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests;

// Every connection the application opens to its database has secure_delete on, so that SQLite overwrites what it
// deletes instead of leaving it in free space (REQ-059). They all pass through DatabaseConnection.
public sealed partial class DatabaseConnectionTests : IDisposable
{
    private const string OnlyPlace = "src/CretFlow.Api/Data/DatabaseConnection.cs";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    // A new way of opening a connection (a SqliteConnection of its own, SqliteFactory, or another UseSqlite) fails this
    // test until it goes through DatabaseConnection.
    [Fact]
    public void Sources_OpenTheDatabaseOnlyThroughDatabaseConnection()
    {
        // Arrange
        var root = RepositoryRoot();
        var sources = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.Contains("/obj/", StringComparison.Ordinal) && !path.Contains("/bin/", StringComparison.Ordinal) && !path.Contains("/Migrations/", StringComparison.Ordinal));

        // Act
        var opening = sources
            .Where(path => path != OnlyPlace && OpensAConnection().IsMatch(File.ReadAllText(Path.Combine(root, path))))
            .ToList();

        // Assert
        Assert.True(File.Exists(Path.Combine(root, OnlyPlace)), $"{OnlyPlace} is missing.");
        Assert.Empty(opening);
    }

    [Fact]
    public async Task Connections_OfTheContextTheFactoryAndDatabaseConnection_HaveSecureDeleteOn()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        await using var scope = application.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CretFlowDbContext>();
        await using var made = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<CretFlowDbContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken);

        // Act
        var fromContext = await SecureDeleteAsync(context);
        var fromFactory = await SecureDeleteAsync(made);
        using var raw = DatabaseConnection.Open(new SqliteDataSource(_directory.DatabasePath).ConnectionString);
        using var command = raw.CreateCommand();
        command.CommandText = "PRAGMA secure_delete";
        var fromRaw = (long)command.ExecuteScalar()!;

        // Assert
        Assert.Equal((1L, 1L, 1L), (fromContext, fromFactory, fromRaw));
    }

    private static async Task<long> SecureDeleteAsync(CretFlowDbContext context)
    {
        await context.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA secure_delete";
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CretFlow.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The tests run outside the repository: CretFlow.slnx not found.");
    }

    [GeneratedRegex(@"\bSqliteConnection\b|\bSqliteFactory\b|\bUseSqlite\b")]
    private static partial Regex OpensAConnection();

    private sealed record SqliteDataSource(string Path)
    {
        public string ConnectionString => new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = Path, Pooling = false }.ToString();
    }
}
