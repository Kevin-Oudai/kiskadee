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

            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path, Encoding.UTF8)) ?? new AppSettings();
            return settings with
            {
                SpeechEngine = string.IsNullOrWhiteSpace(settings.SpeechEngine) ? "Windows" : settings.SpeechEngine,
                SpeechVoice = settings.SpeechVoice ?? string.Empty,
                Mp3Volume = settings.Mp3Volume <= 0 ? 100 : settings.Mp3Volume
            };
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
    bool LocalAiEditor = false,
    string SpeechEngine = "Windows",
    string SpeechVoice = "",
    int SpeechRate = 0,
    int Mp3Volume = 100);
