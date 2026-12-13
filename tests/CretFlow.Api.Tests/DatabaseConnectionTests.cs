using System.Text.RegularExpressions;
using CretFlow.Api.Data;
using Microsoft.Data.Sqlite;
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

    // The pool of the application's connection string is emptied first, and each context keeps its connection open, so
    // every open below gets a new SQLite connection: one the pool kept from an earlier open would carry the setting
    // whether or not this way of opening sets it.
    [Fact]
    public async Task Connections_OfTheContextTheFactoryAndDatabaseConnection_HaveSecureDeleteOn()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        await using var scope = application.Services.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<CretFlowDbContext>>();
        var context = scope.ServiceProvider.GetRequiredService<CretFlowDbContext>();
        await using var made = await factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var openedSynchronously = await factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        SqliteConnection.ClearPool((SqliteConnection)context.Database.GetDbConnection());

        // Act
        var fromContext = await SecureDeleteAsync(context);
        var fromFactory = await SecureDeleteAsync(made);
        openedSynchronously.Database.OpenConnection();
        var fromSynchronousOpen = SecureDelete(openedSynchronously.Database.GetDbConnection());
        using var raw = DatabaseConnection.Open(new SqliteDataSource(_directory.DatabasePath).ConnectionString);
        var fromRaw = SecureDelete(raw);

        // Assert
        Assert.Equal((1L, 1L, 1L, 1L), (fromContext, fromFactory, fromSynchronousOpen, fromRaw));
    }

    private static long SecureDelete(System.Data.Common.DbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA secure_delete";
        return (long)command.ExecuteScalar()!;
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
        public string ConnectionString => new SqliteConnectionStringBuilder { DataSource = Path, Pooling = false }.ToString();
    }
}
