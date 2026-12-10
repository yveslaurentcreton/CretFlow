namespace CretFlow.Api.Tests;

// Reads a file that the running application holds open, such as the SQLite database and its write-ahead log.
internal static class OpenFile
{
    private static readonly TimeSpan RetryFor = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(25);

    // The read shares the file for reading, writing and deletion, or Windows refuses it while SQLite holds it. On macOS
    // the lock .NET takes when it opens a file collides with the lock SQLite holds during a write, so an open (or a read)
    // that falls on a background write fails with an IOException for an instant; it is tried again for a short while.
    // A file that does not exist is not retried.
    public static byte[] ReadAllBytes(string path)
    {
        var deadline = DateTime.UtcNow + RetryFor;
        while (true)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                return copy.ToArray();
            }
            catch (IOException exception) when (exception is not FileNotFoundException and not DirectoryNotFoundException && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(RetryInterval);
            }
        }
    }
}
