using System.Text;
using System.Text.Json;

namespace Kiskadee;

internal sealed class UrlHistoryStore
{
    private readonly int _maxEntries;
    private readonly string _defaultUrl;

    public UrlHistoryStore(string appName, int maxEntries, string defaultUrl)
    {
        _maxEntries = maxEntries;
        _defaultUrl = defaultUrl;
        Path = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            appName,
            "url-history.json");
    }

    public string Path { get; }

    public List<string> Read()
    {
        try
        {
            if (!File.Exists(Path))
            {
                return [_defaultUrl];
            }

            var urls = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path, Encoding.UTF8)) ?? [];
            return Normalize(urls);
        }
        catch
        {
            return [_defaultUrl];
        }
    }

    public List<string> Remember(string url)
    {
        var urls = Normalize(new[] { url }.Concat(Read()));
        var directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(
            Path,
            JsonSerializer.Serialize(urls, new JsonSerializerOptions { WriteIndented = true }),
            Encoding.UTF8);
        return urls;
    }

    private List<string> Normalize(IEnumerable<string> urls)
    {
        return urls
            .Select(url => url.Trim())
            .Where(url => Uri.TryCreate(url, UriKind.Absolute, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(_maxEntries)
            .ToList();
    }
}
