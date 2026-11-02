using VarManager.Core.Data;

namespace VarManager.Core.Settings;

/// <summary>Reads and writes settings.json in the data folder.</summary>
public sealed class SettingsStore
{
    public const string FileName = "settings.json";

    public SettingsStore(string dataDirectory)
    {
        FilePath = Path.Combine(dataDirectory, FileName);
    }

    public string FilePath { get; }

    public DataFileLoadResult<AppSettings> Load() =>
        DataFile.Load(FilePath, () => new AppSettings(), AppSettings.CurrentSchemaVersion, AppSettings.Migrations);

    public void Save(AppSettings settings) => DataFile.Save(FilePath, settings);
}
