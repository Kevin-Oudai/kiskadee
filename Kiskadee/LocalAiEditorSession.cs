using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Kiskadee;

internal sealed class LocalAiEditorSession : IAsyncDisposable
{
    private const string ModelFileName = "qwen2.5-1.5b-instruct-q4_k_m.gguf";
    private const int ContextTokens = 4096;
    private const int MaxChunkCharacters = 3600;
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(90);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly LocalAiEditorBundle _bundle;
    private readonly Action<string> _log;
    private readonly HttpClient _httpClient;
    private readonly Process _process;
    private bool _disposed;

    private LocalAiEditorSession(LocalAiEditorBundle bundle, Action<string> log, HttpClient httpClient, Process process)
    {
        _bundle = bundle;
        _log = log;
        _httpClient = httpClient;
        _process = process;
    }

    public static async Task<LocalAiEditorSession?> TryStartAsync(
        bool enabled,
        string outputFolder,
        Action<string> log,
        CancellationToken token)
    {
        if (!enabled)
        {
            return null;
        }

        var bundle = LocalAiEditorBundle.Resolve();
        var missing = bundle.GetMissingFiles().ToList();
        if (missing.Count > 0)
        {
            log("Local AI editor is enabled, but the bundled AI editor files are missing:");
            foreach (var path in missing)
            {
                log($"  Missing: {path}");
            }

            log("Continuing without the local AI editor. Install the Kiskadee AI Editor Bundle beside Kiskadee.exe to enable it.");
            return null;
        }

        var port = FindOpenLoopbackPort();
        var serverUrl = new Uri($"http://127.0.0.1:{port}/");
        var startInfo = new ProcessStartInfo
        {
            FileName = bundle.ServerPath,
            WorkingDirectory = Path.GetDirectoryName(bundle.ServerPath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("-m");
        startInfo.ArgumentList.Add(bundle.ModelPath);
        startInfo.ArgumentList.Add("--host");
        startInfo.ArgumentList.Add("127.0.0.1");
        startInfo.ArgumentList.Add("--port");
        startInfo.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(ContextTokens.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-t");
        startInfo.ArgumentList.Add(Math.Max(2, Environment.ProcessorCount - 2).ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-np");
        startInfo.ArgumentList.Add("1");

        log($"Starting local AI editor: {bundle.ModelName}");
        var process = Process.Start(startInfo);
        if (process is null)
        {
            log("Could not start the local AI editor process; continuing without AI editing.");
            return null;
        }

        process.OutputDataReceived += (_, args) => LogAiProcessLine(log, args.Data);
        process.ErrorDataReceived += (_, args) => LogAiProcessLine(log, args.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var httpClient = new HttpClient
        {
            BaseAddress = serverUrl,
            Timeout = TimeSpan.FromMinutes(4)
        };

        var session = new LocalAiEditorSession(bundle, log, httpClient, process);
        try
        {
            await session.WaitUntilReadyAsync(token);
            log($"Local AI editor ready on {serverUrl}");
            return session;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log($"Local AI editor failed to start: {ex.GetBaseException().Message}");
            await session.DisposeAsync();
            log("Continuing without the local AI editor.");
            return null;
        }
    }

    public static string DescribeBundleStatus()
    {
        var bundle = LocalAiEditorBundle.Resolve();
        var missing = bundle.GetMissingFiles().ToList();
        if (missing.Count == 0)
        {
            return $"AI editor bundle is installed and ready.\n\nRuntime:\n{bundle.ServerPath}\n\nModel:\n{bundle.ModelPath}";
        }

        var builder = new StringBuilder();
        builder.AppendLine("AI editor bundle is not fully installed.");
        builder.AppendLine();
        builder.AppendLine("Expected files:");
        builder.AppendLine(bundle.ServerPath);
        builder.AppendLine(bundle.ModelPath);
        builder.AppendLine();
        builder.AppendLine("Missing files:");
        foreach (var path in missing)
        {
            builder.AppendLine(path);
        }

        builder.AppendLine();
        builder.AppendLine("Install the Kiskadee AI Editor Bundle beside Kiskadee.exe so the tools folder contains tools\\ai-editor\\runtime and tools\\ai-editor\\models.");
        return builder.ToString();
    }

    public Task<AiEditorResult> EditAsync(
        string text,
        string chapterTitle,
        int chapterIndex,
        CancellationToken token)
    {
        return EditAsync(text, chapterTitle, chapterIndex, string.Empty, token);
    }

    public async Task<AiEditorResult> EditAsync(
        string text,
        string chapterTitle,
        int chapterIndex,
        string characterContext,
        CancellationToken token)
    {
        var original = text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(original))
        {
            return AiEditorResult.Rejected(original, "chapter text is empty");
        }

        var names = NovelTextEditor.DetectCharacterNames(original);
        var chunks = SplitIntoChunks(original, MaxChunkCharacters).ToList();
        var editedChunks = new List<string>(chunks.Count);

        for (var i = 0; i < chunks.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var editedChunk = await EditChunkAsync(
                chunks[i],
                chapterTitle,
                chapterIndex,
                i + 1,
                chunks.Count,
                names,
                characterContext,
                token);
            var validation = ValidateEdit(chunks[i], editedChunk, names, characterContext);
            if (!validation.Accepted)
            {
                return AiEditorResult.Rejected(original, validation.Reason);
            }

            editedChunks.Add(editedChunk);
        }

        var edited = string.Join($"{Environment.NewLine}{Environment.NewLine}", editedChunks).Trim();
        var finalValidation = ValidateEdit(original, edited, names, characterContext);
        return finalValidation.Accepted
            ? AiEditorResult.CreateAccepted(edited, original.Length)
            : AiEditorResult.Rejected(original, finalValidation.Reason);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _httpClient.Dispose();

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }

        try
        {
            await _process.WaitForExitAsync(CancellationToken.None);
        }
        catch
        {
        }

        _process.Dispose();
    }

    private async Task WaitUntilReadyAsync(CancellationToken token)
    {
        var deadline = DateTimeOffset.UtcNow + StartupTimeout;
        Exception? lastError = null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            if (_process.HasExited)
            {
                throw new InvalidOperationException($"llama-server exited with code {_process.ExitCode} before it became ready.");
            }

            try
            {
                using var response = await _httpClient.GetAsync("health", token);
                if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent)
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                lastError = ex;
            }

            try
            {
                using var response = await _httpClient.GetAsync("v1/models", token);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                lastError = ex;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(750), token);
        }

        throw new TimeoutException($"Timed out waiting for llama-server. {lastError?.GetBaseException().Message}");
    }

    private async Task<string> EditChunkAsync(
        string chunk,
        string chapterTitle,
        int chapterIndex,
        int chunkIndex,
        int chunkCount,
        IReadOnlyList<string> names,
        string characterContext,
        CancellationToken token)
    {
        var prompt = BuildPrompt(
            chunk,
            chapterTitle,
            chapterIndex,
            chunkIndex,
            chunkCount,
            names,
            characterContext);
        var request = new ChatCompletionRequest(
            _bundle.ModelName,
            [
                new ChatMessage("system", BuildSystemPrompt()),
                new ChatMessage("user", prompt)
            ],
            Temperature: 0.1,
            TopP: 0.8,
            MaxTokens: Math.Clamp(chunk.Length / 2 + 512, 768, 2200));

        var json = JsonSerializer.Serialize(request, JsonOptions);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _httpClient.PostAsync("v1/chat/completions", content, token);
        var responseText = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"local AI editor returned {(int)response.StatusCode}: {responseText}");
        }

        var completion = JsonSerializer.Deserialize<ChatCompletionResponse>(responseText, JsonOptions);
        var edited = completion?.Choices?.FirstOrDefault()?.Message?.Content?.Trim() ?? string.Empty;
        return StripResponseFences(edited);
    }

    private static string BuildSystemPrompt()
    {
        return string.Join(" ", [
            "You are Kiskadee's local fiction copy editor.",
            "Your job is strictly copy editing.",
            "Fix grammar, spelling, punctuation, spacing, awkward literal translation, and broken line-by-line wording.",
            "Preserve the story, meaning, plot events, dialogue, character names, chapter order, and point of view.",
            "Use the supplied novel character directory only as continuity reference.",
            "Correct a clearly inconsistent gendered pronoun only when the directory provides high-confidence character evidence; never guess gender from a name.",
            "If character evidence is unknown, conflicting, or irrelevant, preserve the source wording.",
            "Do not summarize, censor, add commentary, add scene details, remove dialogue, rename characters, or explain your work.",
            "Return only the edited passage."
        ]);
    }

    private static string BuildPrompt(
        string chunk,
        string chapterTitle,
        int chapterIndex,
        int chunkIndex,
        int chunkCount,
        IReadOnlyList<string> names,
        string characterContext)
    {
        var nameLine = names.Count == 0
            ? "No likely names detected. Preserve all proper nouns exactly as written."
            : string.Join(", ", names.Take(32));
        var context = NormalizeCharacterContext(characterContext);
        return $"""
Chapter title: {chapterTitle}
Chapter number: {chapterIndex}
Chunk: {chunkIndex} of {chunkCount}
Likely character names to preserve exactly: {nameLine}

Novel character directory (continuity reference; it may be incomplete):
{context}

Continuity rule: Fix he/she, him/her, or his/her only when a listed character has high-confidence evidence and the passage is clearly inconsistent. Never infer gender from a name. When uncertain, leave the passage unchanged.

Edit only the passage between the markers. Return only the edited passage.

<<<PASSAGE
{chunk}
PASSAGE
>>>
""";
    }

    private static string NormalizeCharacterContext(string? value)
    {
        const int maxCharacters = 1800;
        var normalized = Regex.Replace(
                value ?? string.Empty,
                @"[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]",
                " ",
                RegexOptions.CultureInvariant)
            .Replace("<<<PASSAGE", "PASSAGE", StringComparison.OrdinalIgnoreCase)
            .Replace(">>>", string.Empty, StringComparison.Ordinal)
            .Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return "No saved character context is available yet.";
        }

        return normalized.Length <= maxCharacters
            ? normalized
            : $"{normalized[..maxCharacters].TrimEnd()}\n[additional lower-priority characters omitted]";
    }

    private static EditValidation ValidateEdit(
        string original,
        string edited,
        IReadOnlyList<string> names,
        string characterContext)
    {
        if (string.IsNullOrWhiteSpace(edited))
        {
            return EditValidation.Rejected("model returned empty text");
        }

        if (Regex.IsMatch(edited, @"\b(as an ai|i cannot|i can't|here is|edited passage)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            return EditValidation.Rejected("model returned commentary instead of only the edited passage");
        }

        var originalLength = Math.Max(1, original.Length);
        var ratio = (double)edited.Length / originalLength;
        if (ratio < 0.55 || ratio > 1.8)
        {
            return EditValidation.Rejected($"edited text length changed too much ({ratio:P0} of input)");
        }

        var missingNames = names
            .Where(name => original.Contains(name, StringComparison.OrdinalIgnoreCase)
                && !edited.Contains(name, StringComparison.OrdinalIgnoreCase))
            .Take(5)
            .ToList();
        if (missingNames.Count > 0)
        {
            return EditValidation.Rejected(
                $"model removed likely character name(s): {string.Join(", ", missingNames)}");
        }

        return ValidateGenderPronounChanges(original, edited, characterContext);
    }

    private static EditValidation ValidateGenderPronounChanges(
        string original,
        string edited,
        string characterContext)
    {
        var originalCounts = CountGenderPronouns(original);
        var editedCounts = CountGenderPronouns(edited);
        if (originalCounts.SequenceEqual(editedCounts))
        {
            return EditValidation.CreateAccepted();
        }

        if (originalCounts.Sum() != editedCounts.Sum())
        {
            return EditValidation.Rejected(
                "model changed the number of gendered pronouns without a safe one-for-one correction");
        }

        var eligibleGenders = ExtractEligibleCurrentGenders(characterContext);
        if (eligibleGenders.Count == 0)
        {
            return EditValidation.Rejected(
                "model changed gendered pronouns without a current high-confidence character");
        }

        string[] genders = ["male", "female", "nonbinary"];
        for (var index = 0; index < genders.Length; index++)
        {
            if (editedCounts[index] > originalCounts[index]
                && !eligibleGenders.Contains(genders[index]))
            {
                return EditValidation.Rejected(
                    $"model introduced {genders[index]} pronouns without matching high-confidence character evidence");
            }
        }

        return EditValidation.CreateAccepted();
    }

    private static int[] CountGenderPronouns(string text)
    {
        var counts = new int[3];
        foreach (Match match in Regex.Matches(
                     text ?? string.Empty,
                     @"\b(?:he|him|his|himself|she|her|hers|herself|they|them|their|theirs|themself|themselves)\b",
                     RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
        {
            switch (match.Value.ToLowerInvariant())
            {
                case "he":
                case "him":
                case "his":
                case "himself":
                    counts[0]++;
                    break;
                case "she":
                case "her":
                case "hers":
                case "herself":
                    counts[1]++;
                    break;
                default:
                    counts[2]++;
                    break;
            }
        }

        return counts;
    }

    private static HashSet<string> ExtractEligibleCurrentGenders(string characterContext)
    {
        var eligible = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Regex.Matches(
                     characterContext ?? string.Empty,
                     @"(?im)^-\s+.+?\s+(?:\u2014|-)\s+(?<gender>male|female|nonbinary)\s+\((?<confidence>\d+)%\s+confidence\).*?present\s+in\s+this\s+passage(?:;[^\r\n]*)?\s*$",
                     RegexOptions.CultureInvariant))
        {
            if (int.TryParse(
                    match.Groups["confidence"].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var confidence)
                && confidence >= 67)
            {
                eligible.Add(match.Groups["gender"].Value);
            }
        }

        return eligible;
    }

    private static IEnumerable<string> SplitIntoChunks(string text, int maxCharacters)
    {
        var normalized = Regex.Replace(text ?? string.Empty, @"\s+", " ").Trim();
        while (normalized.Length > maxCharacters)
        {
            var splitAt = FindChunkSplit(normalized, maxCharacters);
            yield return normalized[..splitAt].Trim();
            normalized = normalized[splitAt..].Trim();
        }

        if (normalized.Length > 0)
        {
            yield return normalized;
        }
    }

    private static int FindChunkSplit(string text, int maxCharacters)
    {
        var searchStart = Math.Min(maxCharacters, text.Length - 1);
        for (var i = searchStart; i >= Math.Max(0, searchStart - 900); i--)
        {
            if (text[i] is '.' or '!' or '?' && i + 1 < text.Length && char.IsWhiteSpace(text[i + 1]))
            {
                return i + 1;
            }
        }

        for (var i = searchStart; i >= Math.Max(0, searchStart - 500); i--)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                return i;
            }
        }

        return maxCharacters;
    }

    private static string StripResponseFences(string value)
    {
        value = value.Trim();
        value = Regex.Replace(value, @"^```(?:text|markdown)?\s*", string.Empty, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        value = Regex.Replace(value, @"\s*```$", string.Empty, RegexOptions.CultureInvariant);
        value = value.Replace("<<<PASSAGE", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("PASSAGE", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(">>>", string.Empty, StringComparison.Ordinal)
            .Trim();
        return value;
    }

    private static int FindOpenLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static void LogAiProcessLine(Action<string> log, string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        if (line.Contains("error", StringComparison.OrdinalIgnoreCase)
            || line.Contains("failed", StringComparison.OrdinalIgnoreCase)
            || line.Contains("listening", StringComparison.OrdinalIgnoreCase)
            || line.Contains("server is listening", StringComparison.OrdinalIgnoreCase))
        {
            log($"AI editor: {line.Trim()}");
        }
    }

    private sealed record LocalAiEditorBundle(string ServerPath, string ModelPath, string ModelName)
    {
        public static LocalAiEditorBundle Resolve()
        {
            var baseDirectories = ResolveBaseDirectories().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var serverPath = baseDirectories
                .Select(directory => Path.Combine(directory, "tools", "ai-editor", "runtime", "llama-server.exe"))
                .FirstOrDefault(File.Exists)
                ?? Path.Combine(baseDirectories[0], "tools", "ai-editor", "runtime", "llama-server.exe");
            var modelPath = baseDirectories
                .Select(directory => Path.Combine(directory, "tools", "ai-editor", "models", ModelFileName))
                .FirstOrDefault(File.Exists)
                ?? Path.Combine(baseDirectories[0], "tools", "ai-editor", "models", ModelFileName);

            return new LocalAiEditorBundle(serverPath, modelPath, Path.GetFileNameWithoutExtension(ModelFileName));
        }

        public IEnumerable<string> GetMissingFiles()
        {
            if (!File.Exists(ServerPath))
            {
                yield return ServerPath;
            }

            if (!File.Exists(ModelPath))
            {
                yield return ModelPath;
            }
        }

        private static IEnumerable<string> ResolveBaseDirectories()
        {
            yield return AppContext.BaseDirectory;

            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(directory.FullName, "tools")))
                {
                    yield return directory.FullName;
                }

                directory = directory.Parent;
            }
        }
    }

    private sealed record ChatCompletionRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("messages")] IReadOnlyList<ChatMessage> Messages,
        [property: JsonPropertyName("temperature")] double Temperature,
        [property: JsonPropertyName("top_p")] double TopP,
        [property: JsonPropertyName("max_tokens")] int MaxTokens,
        [property: JsonPropertyName("stream")] bool Stream = false);

    private sealed record ChatMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);

    private sealed record ChatCompletionResponse(
        [property: JsonPropertyName("choices")] IReadOnlyList<ChatChoice>? Choices);

    private sealed record ChatChoice(
        [property: JsonPropertyName("message")] ChatMessage? Message);

    private sealed record EditValidation(bool Accepted, string Reason)
    {
        public static EditValidation CreateAccepted() => new(true, string.Empty);
        public static EditValidation Rejected(string reason) => new(false, reason);
    }
}

internal sealed record AiEditorResult(bool Accepted, string Text, int InputLength, string Reason)
{
    public static AiEditorResult CreateAccepted(string text, int inputLength) => new(true, text, inputLength, string.Empty);
    public static AiEditorResult Rejected(string text, string reason) => new(false, text, text.Length, reason);
}
