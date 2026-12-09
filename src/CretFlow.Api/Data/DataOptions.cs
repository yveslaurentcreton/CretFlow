using System.ComponentModel.DataAnnotations;
using Microsoft.Data.Sqlite;

namespace CretFlow.Api.Data;

internal sealed class DataOptions
{
    public const string DatabaseFileName = "cretflow.db";

    [ConfigurationKeyName("CRETFLOW_DATA_DIR")]
    [Required(ErrorMessage = "CRETFLOW_DATA_DIR must name the data directory, for example /data.")]
    public string DataDirectory { get; set; } = "/data";

    [ConfigurationKeyName("CRETFLOW_KEYS_DIR")]
    [Required(ErrorMessage = "CRETFLOW_KEYS_DIR must name the key ring directory, for example /keys.")]
    public string KeysDirectory { get; set; } = "/keys";

    [ConfigurationKeyName("CRETFLOW_MIGRATE_ON_START")]
    public bool MigrateOnStart { get; set; } = true;

    // Methods, not properties: options validation reads every property, also before the paths are valid.
    public string DatabasePath() => Path.Combine(Path.GetFullPath(DataDirectory), DatabaseFileName);

    public string BackupsDirectory() => Path.Combine(Path.GetFullPath(DataDirectory), "backups");

    public string FullKeysDirectory() => Path.GetFullPath(KeysDirectory);

    public string ConnectionString() => new SqliteConnectionStringBuilder { DataSource = DatabasePath() }.ToString();
}
