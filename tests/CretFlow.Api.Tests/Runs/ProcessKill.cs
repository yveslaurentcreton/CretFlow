using CretFlow.Api.Data;
using CretFlow.Api.Runs;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// A process kill at a chosen hook: the data directory is copied as it is at that moment, with the SQLite online backup
// that DatabaseBackup writes (a file copy of a database in WAL mode is not consistent) and the key ring as files, and the
// run is aborted there, so nothing it would do afterwards reaches the copy. RunWorld.RestartOn then starts a fresh
// application on the copy with the same fake provider objects.
internal sealed class ProcessKill
{
    private readonly RunHook _at;
    private readonly int _occurrence;
    private int _seen;

    private ProcessKill(RunHook at, int occurrence)
    {
        _at = at;
        _occurrence = occurrence;
    }

    // The data directory as the kill left it; set once the kill happened.
    public TestDirectory? Copy { get; private set; }

    // Kills the world's process at the given occurrence of the hook (1 for the first).
    public static ProcessKill At(RunWorld world, RunHook hook, int occurrence = 1)
    {
        var kill = new ProcessKill(hook, occurrence);
        world.AtHook = kill.OnHookAsync;
        return kill;
    }

    private Task OnHookAsync(RunHook hook, IServiceProvider services)
    {
        if (hook != _at || ++_seen != _occurrence)
        {
            return Task.CompletedTask;
        }

        var copy = new TestDirectory();
        var backup = services.GetRequiredService<DatabaseBackup>().BackUp(BackupKind.Manual);
        var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<DataOptions>>().Value;
        Directory.CreateDirectory(copy.DataDirectory);
        File.Move(Path.Combine(options.BackupsDirectory(), backup.FileName), copy.DatabasePath);
        Directory.CreateDirectory(copy.KeysDirectory);
        foreach (var key in Directory.GetFiles(options.FullKeysDirectory()))
        {
            File.Copy(key, Path.Combine(copy.KeysDirectory, Path.GetFileName(key)));
        }

        Copy = copy;
        throw new ProcessKilledException(hook);
    }
}

internal sealed class ProcessKilledException(RunHook hook) : Exception($"The process was killed at {hook}.");
