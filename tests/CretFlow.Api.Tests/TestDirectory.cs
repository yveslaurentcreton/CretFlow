using Microsoft.Data.Sqlite;

namespace CretFlow.Api.Tests;

internal sealed class TestDirectory : IDisposable
{
    public TestDirectory()
    {
        Root = Path.Combine(Path.GetTempPath(), "cretflow-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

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
