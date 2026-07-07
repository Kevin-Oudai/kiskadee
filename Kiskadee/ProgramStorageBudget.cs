namespace Kiskadee;

internal static class ProgramStorageBudget
{
    public const long MaxBytes = 20L * 1024 * 1024 * 1024;

    public static void EnsureWithinBudget(string rootFolder, long estimatedAdditionalBytes, string operationName)
    {
        var usage = GetUsage(rootFolder);
        var additionalBytes = Math.Max(0, estimatedAdditionalBytes);
        if (usage.TotalBytes + additionalBytes <= MaxBytes)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Storage limit reached before {operationName}.\n\n" +
            $"Current program usage: {FormatBytes(usage.TotalBytes)}\n" +
            $"Operation estimate: {FormatBytes(additionalBytes)}\n" +
            $"Program limit: {FormatBytes(MaxBytes)}\n\n" +
            "Free space from the output folder or purge old transfer backups, then try again.");
    }

    public static StorageUsage GetUsage(string rootFolder)
    {
        if (string.IsNullOrWhiteSpace(rootFolder) || !Directory.Exists(rootFolder))
        {
            return new StorageUsage(0, 0);
        }

        var fileCount = 0;
        long totalBytes = 0;

        try
        {
            foreach (var file in Directory.EnumerateFiles(rootFolder, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var info = new FileInfo(file);
                    totalBytes += info.Length;
                    fileCount++;
                }
                catch
                {
                    // Ignore files that are being moved, deleted, or written.
                }
            }
        }
        catch
        {
            // Return the usage gathered so far. Budget checks remain conservative.
        }

        return new StorageUsage(totalBytes, fileCount);
    }

    public static long EstimateSpeechOutputBytes(string content, bool makeMp3)
    {
        var words = Math.Max(1, content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);
        var estimatedSeconds = Math.Max(45, (int)Math.Ceiling(words / 150.0 * 60));
        const long mono16Bit22KhzBytesPerSecond = 44_100;
        var wavBytes = estimatedSeconds * mono16Bit22KhzBytesPerSecond;

        // MP3 generation temporarily holds the WAV and final MP3. The MP3 is much
        // smaller, but reserve a little extra so the check errs on the safe side.
        return makeMp3 ? wavBytes + wavBytes / 4 : wavBytes;
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.##} {units[unit]}";
    }
}

internal sealed record StorageUsage(long TotalBytes, int FileCount);
