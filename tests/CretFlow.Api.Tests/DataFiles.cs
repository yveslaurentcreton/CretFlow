namespace CretFlow.Api.Tests;

// The files of a data directory as the running application left them, for a test that searches every byte on disk,
// the write-ahead log included. Call it after the work under test has finished, so no write is under way.
//
// Without a hold the files change between the listing and the reads: when the last open connection to the database
// closes (Microsoft.Data.Sqlite pools them, and SqliteConnection.ClearAllPools in any parallel test closes this
// application's as well), SQLite checkpoints the write-ahead log into the database and deletes the -wal and -shm files.
// A listed file is then missing, and content read from neither file in time is missed.
//
// The hold is a connection of its own inside a read transaction. While it is open no other connection is the last
// one, so no close checkpoints or deletes a file, and its read mark keeps the write-ahead log from being reset or
// truncated. With no writer the files stay as they are; the database is still read before its write-ahead log, because
// a checkpoint only moves content from the log into the database.
internal static class DataFiles
{
    public static IReadOnlyList<DataFile> Read(TestDirectory directory, string searchPattern = "*", SearchOption searchOption = SearchOption.AllDirectories)
    {
        using var hold = SqliteFile.Open(directory.DatabasePath);
        using var transaction = hold.BeginTransaction(deferred: true);
        using (var read = hold.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT COUNT(*) FROM sqlite_master";
            read.ExecuteScalar();
        }

        // Ordinal order puts cretflow.db before cretflow.db-shm and cretflow.db-wal.
        return [.. Directory.GetFiles(directory.DataDirectory, searchPattern, searchOption)
            .Order(StringComparer.Ordinal)
            .Select(path => new DataFile(Path.GetRelativePath(directory.DataDirectory, path), OpenFile.ReadAllBytes(path)))];
    }
}

// A file of the data directory: its path relative to the directory, and its bytes.
internal sealed record DataFile(string Name, byte[] Content);
