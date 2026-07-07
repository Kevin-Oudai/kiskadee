using System.Text;
using System.Text.Json;

namespace Kiskadee;

internal sealed class AppSettingsStore
{
    public AppSettingsStore(string appName)
    {
        Path = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            appName,
            "settings.json");
    }

    public string Path { get; }

    public AppSettings Read()
    {
        try
        {
            if (!File.Exists(Path))
            {
                return new AppSettings();
            }

            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path, Encoding.UTF8)) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        var directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(
            Path,
            JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }),
            Encoding.UTF8);
    }
}

internal sealed record AppSettings(
    bool AutoAudioWorkers = true,
    int AudioWorkers = 3,
    string DefaultOutputFolder = "",
    bool EditorCleanup = false,
    bool LocalAiEditor = false);
