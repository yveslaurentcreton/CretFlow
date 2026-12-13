using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CretFlow.Api.Data;

// The one place through which CretFlow opens connections to its database: EF Core's contexts and the raw connections
// of the online backup. Each gets secure_delete, so SQLite overwrites with zeros what it deletes or replaces instead of
// leaving it in the free space of a page or in a free page: a title the retention cleared, or a run it deleted, is gone
// from the file and not only from the tables (REQ-059). secure_delete is a setting of the connection, not of the file,
// so every connection that is opened sets it. DatabaseConnectionTests fails when source code elsewhere opens one.
internal static class DatabaseConnection
{
    private const string SecureDeleteSql = "PRAGMA secure_delete = ON;";

    public static DbContextOptionsBuilder UseCretFlowDatabase(this DbContextOptionsBuilder options, string connectionString) =>
        options.UseSqlite(connectionString).AddInterceptors(SecureDelete.Instance);

    // A raw connection, opened, for what EF Core does not offer, such as the online backup.
    public static SqliteConnection Open(string connectionString)
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            TurnOnSecureDelete(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void TurnOnSecureDelete(DbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = SecureDeleteSql;
        command.ExecuteNonQuery();
    }

    private sealed class SecureDelete : DbConnectionInterceptor
    {
        public static readonly SecureDelete Instance = new();

        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => TurnOnSecureDelete(connection);

        public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = SecureDeleteSql;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
