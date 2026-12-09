using Microsoft.Data.Sqlite;

namespace CretFlow.Api.Tests;

internal sealed class TestDirectory : IDisposable
{
    // A disk that stalls on fsync makes tests on a real SQLite file run into their bounded waits; this variable
    // moves the test directories elsewhere, for example to a memory-backed /dev/shm.
    public const string ParentVariable = "CRETFLOW_TEST_DIR";

    public TestDirectory()
    {
        Root = Path.Combine(Parent(Environment.GetEnvironmentVariable(ParentVariable)), "cretflow-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public static string Parent(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? Path.GetTempPath() : Path.GetFullPath(configured);

    public string Root { get; }

    public string DataDirectory => Path.Combine(Root, "data");

    public string KeysDirectory => Path.Combine(Root, "keys");

    public string WebRootDirectory => Path.Combine(Root, "wwwroot");

    public string DatabasePath => Path.Combine(DataDirectory, "cretflow.db");

    public string BackupsDirectory => Path.Combine(DataDirectory, "backups");

    public IReadOnlyList<string> Backups(string kind) =>
        Directory.Exists(BackupsDirectory)
            ? Directory.GetFiles(BackupsDirectory, $"cretflow-{kind}-*.db").Order(StringComparer.Ordinal).ToList()
            : [];

    public void Dispose()
    {
        // Pooled SQLite connections keep the files open, which blocks the delete on Windows.
        SqliteConnection.ClearAllPools();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 10)
            {
                Thread.Sleep(100 * attempt);
            }
            catch (UnauthorizedAccessException) when (attempt < 10)
            {
                Thread.Sleep(100 * attempt);
            }
        }
    }
}
