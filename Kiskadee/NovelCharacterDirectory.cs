using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Kiskadee;

/// <summary>
/// Keeps one incrementally updated, persistent character directory for a novel.
/// A caller should load one instance at the start of a novel run and reuse it for
/// every chapter in that run.
/// </summary>
internal sealed class NovelCharacterDirectory : IAsyncDisposable
{
    private const int CurrentSchemaVersion = 1;
    private const int MaximumAutomaticCandidatesPerChapter = 48;
    private const int MaximumDescriptionsPerObservation = 4;
    private const int MaximumContextCharacters = 24;

    private const string NameTokenPattern = @"[\p{Lu}][\p{L}\p{M}'’-]{1,39}";
    private const string FullNamePattern = NameTokenPattern + @"(?:\s+" + NameTokenPattern + @"){0,2}";
    private const string RoleTermPattern =
        @"(?:man|woman|boy|girl|male|female|gentleman|warrior|mage|wizard|witch|doctor|healer|student|teacher|leader|chief|king|queen|prince|princess|emperor|empress|duke|duchess|lord|lady|knight|captain|guard|servant|maid|friend|rival|brother|sister|mother|father|son|daughter|wife|husband|uncle|aunt|grandfather|grandmother|child|elder|master|disciple|non-?binary)";
    private const string MasculineIdentityTermPattern =
        @"(?:man|boy|male|gentleman|father|dad|son|brother|husband|uncle|grandfather|king|prince|emperor|duke|lord)";
    private const string FeminineIdentityTermPattern =
        @"(?:woman|girl|female|mother|mom|daughter|sister|wife|aunt|grandmother|queen|princess|empress|duchess|lady)";
    private const string NeutralIdentityTermPattern = @"(?:non-?binary|gender[- ]neutral)";
    private const string PredicateDescriptorBodyPattern =
        @"(?:(?:a|an|the|his|her|their)\s+)?(?:(?!(?:not|no|never|neither|without|isn['’]?t|wasn['’]?t|weren['’]?t|to|with|for|from|by|of|at|in|on|near|beside|behind|before|after|about|toward|towards|as|like|than|who|that|which|and|or|but|while)\b)[\p{L}\p{M}'’-]+\s+){0,3}";
    private const string AppositionDescriptorBodyPattern =
        @"(?:(?:a|an|the)\s+)?(?:(?!(?:not|no|never|neither|without|isn['’]?t|wasn['’]?t|weren['’]?t|to|with|for|from|by|of|at|in|on|near|beside|behind|before|after|about|toward|towards|as|like|than|who|that|which|and|or|but|while)\b)[\p{L}\p{M}'’-]+\s+){0,3}";
    private const string PredicateDescriptorPrefixPattern = "^" + PredicateDescriptorBodyPattern;

    private static readonly Regex SingleNamePattern = new(
        $@"(?<![\p{{L}}\p{{M}}\p{{N}}_'’-])(?<name>{NameTokenPattern})(?![\p{{L}}\p{{M}}\p{{N}}_'’-])",
        RegexOptions.CultureInvariant);

    private static readonly Regex DialogueNamePattern = new(
        $@"(?<![\p{{L}}\p{{M}}\p{{N}}_'’-])(?<name>{FullNamePattern})\s+(?i:said|asked|replied|answered|whispered|shouted|muttered|called|sighed|laughed|snorted|continued|exclaimed|yelled|cried|remarked|added)\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex HonorificNamePattern = new(
        $@"\b(?<title>(?i:Mr|Mister|Sir|Lord|King|Prince|Emperor|Duke|Father|Mrs|Miss|Ms|Madam|Lady|Queen|Princess|Empress|Duchess|Mother))\.?\s+(?<name>{FullNamePattern})",
        RegexOptions.CultureInvariant);

    private static readonly Regex AliasPattern = new(
        $@"(?<primary>{FullNamePattern})\s*,?\s*(?i:also\s+known\s+as|also\s+called|known\s+as|a\.?\s*k\.?\s*a\.?)\s+(?<alias>{FullNamePattern})",
        RegexOptions.CultureInvariant);

    private static readonly Regex ExplicitIdentityNamePattern = new(
        $@"(?<![\p{{L}}\p{{M}}\p{{N}}_'’-])(?<name>{FullNamePattern})(?![\p{{L}}\p{{M}}\p{{N}}_'’-])\s+(?i:is|was|became|seems?\s+to\s+be|appears?\s+to\s+be)\s+(?<description>(?i:{PredicateDescriptorBodyPattern}{RoleTermPattern}\b(?!['’]s\b)))",
        RegexOptions.CultureInvariant);

    private static readonly Regex ExplicitAppositionNamePattern = new(
        $@"(?<![\p{{L}}\p{{M}}\p{{N}}_'’-])(?<name>{FullNamePattern})(?![\p{{L}}\p{{M}}\p{{N}}_'’-])\s*[:,]\s*(?<description>(?i:{AppositionDescriptorBodyPattern}{RoleTermPattern}\b(?!['’]s\b)))",
        RegexOptions.CultureInvariant);

    private static readonly Regex LeadingRoleDescriptionPattern = new(
        $@"{PredicateDescriptorPrefixPattern}{RoleTermPattern}\b(?!['’]s\b)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex LeadingMasculineIdentityPattern = new(
        $@"{PredicateDescriptorPrefixPattern}{MasculineIdentityTermPattern}\b(?!['’]s\b)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex LeadingFeminineIdentityPattern = new(
        $@"{PredicateDescriptorPrefixPattern}{FeminineIdentityTermPattern}\b(?!['’]s\b)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex LeadingNeutralIdentityPattern = new(
        $@"{PredicateDescriptorPrefixPattern}{NeutralIdentityTermPattern}\b(?!['’]s\b)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex PronounPattern = new(
        @"\b(?:he|him|his|himself|she|her|hers|herself|they|them|their|theirs|themself|themselves)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex SentenceSplitPattern = new(
        @"(?<=[.!?])\s+|[\r\n]+",
        RegexOptions.CultureInvariant);

    private static readonly HashSet<string> NameStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "About", "Above", "After", "Again", "Against", "Almost", "Along", "Already", "Also", "Although",
        "Always", "Among", "Another", "Around", "Away", "Back", "Because", "Before", "Behind", "Below",
        "Between", "Both", "Chapter", "Could", "Down", "Each", "Either", "Enough", "Even", "Every",
        "Everyone", "Everything", "First", "From", "Great", "Here", "However", "Inside", "Instead", "Into",
        "Just", "Last", "Later", "Like", "Little", "Long", "Many", "Maybe", "More", "Most", "Much", "Never",
        "Next", "Nobody", "Nothing", "Now", "Once", "Only", "Other", "Otherwise", "Outside", "Over",
        "Perhaps", "Really", "Several", "Since", "Someone", "Something", "Still", "Such", "That", "Then",
        "There", "These", "They", "This", "Those", "Though", "Through", "Today", "Together", "Under",
        "Until", "Upon", "Very", "What", "When", "Where", "Whether", "While", "With", "Without", "Would",
        "Yes", "Yesterday", "You", "Your", "He", "Him", "His", "She", "Her", "Hers", "It", "Its",
        "We", "Our", "Ours", "They", "Them", "Their", "Theirs", "The", "And", "But", "For", "Nor",
        "Yet", "One", "Two", "Three", "All", "Any", "None", "Else", "Who", "Whom", "Whose", "Why",
        "How", "Tomorrow", "Tonight", "As", "If", "No", "So", "To", "Of", "On", "At", "By",
        "Or", "In", "An"
    };

    private static readonly HashSet<string> MasculineTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mr", "Mister", "Sir", "Lord", "King", "Prince", "Emperor", "Duke", "Father"
    };

    private static readonly HashSet<string> FeminineTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mrs", "Miss", "Ms", "Madam", "Lady", "Queen", "Princess", "Empress", "Duchess", "Mother"
    };

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Regex> _mentionPatternCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _backupPath;
    private readonly string _legacyGlossaryPath;
    private readonly Action<string>? _log;
    private NovelCharacterDirectoryDocument _document;
    private bool _dirty;
    private bool _disposed;
    private bool _preserveExistingBackupOnNextSave;

    private NovelCharacterDirectory(
        string filePath,
        string markdownPath,
        string legacyGlossaryPath,
        NovelCharacterDirectoryDocument document,
        Action<string>? log)
    {
        FilePath = filePath;
        MarkdownPath = markdownPath;
        _backupPath = $"{filePath}.bak";
        _legacyGlossaryPath = legacyGlossaryPath;
        _document = document;
        _log = log;
    }

    public string FilePath { get; }
    public string MarkdownPath { get; }

    public static string GetJsonPath(string outputFolder, string novelSlug)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(novelSlug);
        return Path.Combine(
            Path.GetFullPath(outputFolder),
            $"editor_character_directory_{SanitizeFilePart(novelSlug)}.json");
    }

    public static string GetMarkdownPath(string outputFolder, string novelSlug)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(novelSlug);
        return Path.Combine(
            Path.GetFullPath(outputFolder),
            $"editor_character_directory_{SanitizeFilePart(novelSlug)}.md");
    }

    public static async Task<NovelCharacterDirectory> LoadAsync(
        string outputFolder,
        string novelSlug,
        Action<string>? log,
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(novelSlug);
        token.ThrowIfCancellationRequested();

        var fullOutputFolder = Path.GetFullPath(outputFolder);
        Directory.CreateDirectory(fullOutputFolder);
        var safeSlug = SanitizeFilePart(novelSlug);
        var filePath = GetJsonPath(fullOutputFolder, safeSlug);
        var markdownPath = GetMarkdownPath(fullOutputFolder, safeSlug);
        var backupPath = $"{filePath}.bak";
        var legacyGlossaryPath = Path.Combine(fullOutputFolder, $"editor_name_glossary_{safeSlug}.txt");

        var document = await TryReadDocumentAsync(filePath, token);
        var recoveredFromBackup = false;
        if (document is null && File.Exists(filePath))
        {
            log?.Invoke($"Character directory could not be read; trying its last-good backup: {filePath}");
        }

        if (document is null)
        {
            document = await TryReadDocumentAsync(backupPath, token);
            if (document is not null)
            {
                recoveredFromBackup = true;
                log?.Invoke("Recovered the character directory from its last-good backup.");
            }
        }

        document ??= new NovelCharacterDirectoryDocument
        {
            NovelSlug = novelSlug.Trim(),
            CreatedUtc = DateTimeOffset.UtcNow,
            UpdatedUtc = DateTimeOffset.UtcNow
        };

        if (document.SchemaVersion > CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"The character directory uses schema {document.SchemaVersion}, but this Kiskadee build supports up to schema {CurrentSchemaVersion}.");
        }

        var directory = new NovelCharacterDirectory(filePath, markdownPath, legacyGlossaryPath, document, log)
        {
            _preserveExistingBackupOnNextSave = recoveredFromBackup
        };
        directory.NormalizeLoadedDocument(novelSlug);
        var importedCount = await directory.ImportLegacyGlossaryLockedAsync(token);
        if (importedCount > 0 || recoveredFromBackup || !File.Exists(markdownPath))
        {
            directory._dirty = true;
            await directory.SaveAsync(token);
            if (importedCount > 0)
            {
                log?.Invoke($"Character directory imported {importedCount:N0} name(s) from the existing editor glossary.");
            }
        }

        log?.Invoke(
            $"Character directory loaded once for this novel: {directory._document.Characters.Count:N0} character(s), {directory._document.Chapters.Count:N0} observed chapter(s).");
        return directory;
    }

    public async Task<NovelCharacterDirectoryUpdateResult> UpdateChapterAsync(
        int chapterIndex,
        string chapterTitle,
        string chapterText,
        IEnumerable<string>? detectedNames,
        CancellationToken token)
    {
        var source = chapterText ?? string.Empty;
        var normalizedDetectedNames = NormalizeDetectedNames(detectedNames);
        var contentHash = ComputeObservationHash(source, normalizedDetectedNames);

        await _gate.WaitAsync(token);
        try
        {
            ThrowIfDisposed();
            token.ThrowIfCancellationRequested();

            var existingChapter = FindChapter(chapterIndex, chapterTitle);
            if (existingChapter is not null
                && string.Equals(existingChapter.ContentHash, contentHash, StringComparison.OrdinalIgnoreCase))
            {
                var unchangedNames = existingChapter.Observations
                    .Select(observation => FindCharacterById(observation.CharacterId)?.Name)
                    .OfType<string>()
                    .OrderByDescending(name => FindCharacterByNameOrAlias(name)?.OccurrenceCount ?? 0)
                    .ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                return new NovelCharacterDirectoryUpdateResult(
                    Changed: false,
                    NewCharacters: 0,
                    TotalCharacters: _document.Characters.Count,
                    ChapterCharacters: unchangedNames,
                    DirectoryPath: FilePath);
            }

            var idsBeforeUpdate = _document.Characters
                .Select(character => character.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            DiscoverAndMergeCharacters(source, normalizedDetectedNames, token);
            var observations = BuildChapterObservations(source, token);

            if (existingChapter is not null)
            {
                _document.Chapters.Remove(existingChapter);
            }

            _document.Chapters.Add(new NovelCharacterChapterState
            {
                ChapterIndex = chapterIndex,
                ChapterTitle = NormalizeSingleLine(chapterTitle, 180),
                ContentHash = contentHash,
                ObservedUtc = DateTimeOffset.UtcNow,
                Observations = observations
            });

            RecalculateAggregates();
            _document.UpdatedUtc = DateTimeOffset.UtcNow;
            _dirty = true;
            await PersistLockedAsync(token);

            var chapterCharacters = observations
                .Select(observation => FindCharacterById(observation.CharacterId))
                .OfType<NovelCharacterState>()
                .OrderByDescending(character => character.OccurrenceCount)
                .ThenBy(character => character.Name, StringComparer.OrdinalIgnoreCase)
                .Select(character => character.Name)
                .ToList();
            var newCharacterCount = _document.Characters.Count(character => !idsBeforeUpdate.Contains(character.Id));

            return new NovelCharacterDirectoryUpdateResult(
                Changed: true,
                NewCharacters: newCharacterCount,
                TotalCharacters: _document.Characters.Count,
                ChapterCharacters: chapterCharacters,
                DirectoryPath: FilePath);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Returns the visible directory ordering: recurring characters first, then
    /// lower-frequency and glossary-only names.
    /// </summary>
    public async Task<IReadOnlyList<NovelCharacterProfile>> GetCharactersAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            ThrowIfDisposed();
            return _document.Characters
                .OrderByDescending(character => character.OccurrenceCount)
                .ThenByDescending(character => character.ChapterCount)
                .ThenBy(character => character.Name, StringComparer.OrdinalIgnoreCase)
                .Select(CreateProfile)
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Formats a bounded prompt section for the AI editor. Characters present in
    /// the current passage are included first; each group is ordered by total
    /// occurrence count so recurring characters remain the easiest to find.
    /// </summary>
    public async Task<string> BuildEditorContextAsync(
        string chapterText,
        IEnumerable<string>? detectedNames,
        int maxCharacters,
        CancellationToken token)
    {
        if (maxCharacters < 400)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCharacters), "Character context must allow at least 400 characters.");
        }

        var normalizedDetectedNames = NormalizeDetectedNames(detectedNames);
        var observationHash = ComputeObservationHash(chapterText ?? string.Empty, normalizedDetectedNames);
        IReadOnlyList<NovelCharacterProfile> profiles;
        IReadOnlyDictionary<string, int> currentOccurrences;
        await _gate.WaitAsync(token);
        try
        {
            ThrowIfDisposed();
            profiles = _document.Characters.Select(CreateProfile).ToList();
            currentOccurrences = _document.Chapters
                .LastOrDefault(chapter => string.Equals(
                    chapter.ContentHash,
                    observationHash,
                    StringComparison.OrdinalIgnoreCase))
                ?.Observations
                .GroupBy(observation => observation.CharacterId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.Sum(observation => Math.Max(0, observation.Occurrences)),
                    StringComparer.OrdinalIgnoreCase)
                ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            _gate.Release();
        }

        if (profiles.Count == 0)
        {
            return string.Empty;
        }

        var detected = normalizedDetectedNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ranked = profiles
            .Select(profile =>
            {
                var currentMentions = currentOccurrences.TryGetValue(profile.Id, out var occurrences)
                    ? occurrences
                    : 0;
                var explicitlyDetected = detected.Contains(profile.Name)
                    || profile.Aliases.Any(detected.Contains);
                return new
                {
                    Profile = profile,
                    Current = currentMentions > 0 || explicitlyDetected,
                    CurrentMentions = currentMentions
                };
            })
            .OrderByDescending(item => item.Current)
            .ThenByDescending(item => item.Profile.OccurrenceCount)
            .ThenByDescending(item => item.CurrentMentions)
            .ThenBy(item => item.Profile.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaximumContextCharacters)
            .ToList();

        var builder = new StringBuilder(Math.Min(maxCharacters, 2048));
        builder.AppendLine("Persistent novel character directory:");
        builder.AppendLine(
            "Use explicit gender and description facts for continuity. If source pronouns conflict, correct them only when the antecedent is unambiguous. Do not guess facts marked unknown.");

        var added = 0;
        foreach (var item in ranked)
        {
            token.ThrowIfCancellationRequested();
            var line = FormatContextLine(item.Profile, item.Current);
            if (builder.Length + line.Length + Environment.NewLine.Length > maxCharacters)
            {
                continue;
            }

            builder.AppendLine(line);
            added++;
        }

        return added == 0 ? string.Empty : builder.ToString().TrimEnd();
    }

    public Task<string> BuildEditorContextAsync(
        string chapterText,
        IEnumerable<string>? detectedNames,
        CancellationToken token)
    {
        return BuildEditorContextAsync(chapterText, detectedNames, maxCharacters: 1800, token);
    }

    public Task<string> BuildContextAsync(
        string chapterText,
        IEnumerable<string>? detectedNames,
        CancellationToken token)
    {
        return BuildEditorContextAsync(chapterText, detectedNames, maxCharacters: 1800, token);
    }

    public Task<string> BuildContextAsync(string chapterText, CancellationToken token)
    {
        return BuildEditorContextAsync(chapterText, detectedNames: null, maxCharacters: 1800, token);
    }

    public async Task SaveAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            ThrowIfDisposed();
            await PersistLockedAsync(token);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                await PersistLockedAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _log?.Invoke(
                    $"Character directory could not save while closing; audio processing can continue: {ex.GetBaseException().Message}");
            }

            _disposed = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<NovelCharacterDirectoryDocument?> TryReadDocumentAsync(
        string path,
        CancellationToken token)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 16 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            return await JsonSerializer.DeserializeAsync<NovelCharacterDirectoryDocument>(stream, JsonOptions, token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private async Task<int> ImportLegacyGlossaryLockedAsync(CancellationToken token)
    {
        if (!File.Exists(_legacyGlossaryPath))
        {
            return 0;
        }

        string content;
        try
        {
            content = await File.ReadAllTextAsync(_legacyGlossaryPath, token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke($"Could not import the existing name glossary: {ex.GetBaseException().Message}");
            return 0;
        }

        var imported = 0;
        foreach (var rawLine in content.Split(["\r\n", "\n"], StringSplitOptions.None))
        {
            token.ThrowIfCancellationRequested();
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var name = NormalizeName(line);
            if (!IsPlausibleName(name) || FindCharacterByNameOrAlias(name) is not null)
            {
                continue;
            }

            _document.Characters.Add(CreateCharacter(name, "legacy-glossary"));
            imported++;
        }

        if (imported > 0)
        {
            RecalculateAggregates();
            _document.UpdatedUtc = DateTimeOffset.UtcNow;
        }

        return imported;
    }

    private void NormalizeLoadedDocument(string novelSlug)
    {
        _document.SchemaVersion = CurrentSchemaVersion;
        _document.NovelSlug = string.IsNullOrWhiteSpace(_document.NovelSlug)
            ? novelSlug.Trim()
            : _document.NovelSlug.Trim();
        if (_document.CreatedUtc == default)
        {
            _document.CreatedUtc = DateTimeOffset.UtcNow;
        }

        if (_document.UpdatedUtc == default)
        {
            _document.UpdatedUtc = _document.CreatedUtc;
        }

        _document.Characters ??= [];
        _document.Chapters ??= [];

        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalizedCharacters = new List<NovelCharacterState>(_document.Characters.Count);
        foreach (var character in _document.Characters)
        {
            var name = NormalizeName(character.Name);
            if (!IsPlausibleName(name))
            {
                continue;
            }

            character.Id = string.IsNullOrWhiteSpace(character.Id) || !usedIds.Add(character.Id)
                ? Guid.NewGuid().ToString("N")
                : character.Id.Trim();
            usedIds.Add(character.Id);
            character.Name = name;
            character.Source = string.IsNullOrWhiteSpace(character.Source) ? "automatic" : character.Source.Trim();
            character.Aliases = (character.Aliases ?? [])
                .Select(NormalizeName)
                .Where(alias => IsPlausibleName(alias) && !string.Equals(alias, name, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(alias => alias, StringComparer.OrdinalIgnoreCase)
                .ToList();
            character.ManualGender = NormalizeManualGender(character.ManualGender);
            character.ManualDescription = NormalizeSingleLine(character.ManualDescription, 180);
            character.PronounEvidence ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            normalizedCharacters.Add(character);
        }

        _document.Characters = MergeDuplicateCharacters(normalizedCharacters);

        foreach (var chapter in _document.Chapters)
        {
            chapter.ChapterTitle = NormalizeSingleLine(chapter.ChapterTitle, 180);
            chapter.ContentHash = chapter.ContentHash?.Trim() ?? string.Empty;
            chapter.Observations ??= [];
            chapter.Observations = chapter.Observations
                .Where(observation => usedIds.Contains(observation.CharacterId))
                .GroupBy(observation => observation.CharacterId, StringComparer.OrdinalIgnoreCase)
                .Select(group => MergeObservations(group))
                .ToList();
        }

        _document.Chapters = _document.Chapters
            .GroupBy(GetChapterIdentity, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(chapter => chapter.ObservedUtc).First())
            .OrderBy(chapter => chapter.ChapterIndex)
            .ThenBy(chapter => chapter.ChapterTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();
        RecalculateAggregates();
    }

    private static List<NovelCharacterState> MergeDuplicateCharacters(IEnumerable<NovelCharacterState> characters)
    {
        var result = new List<NovelCharacterState>();
        foreach (var group in characters.GroupBy(character => character.Name, StringComparer.OrdinalIgnoreCase))
        {
            var canonical = group
                .OrderByDescending(character => character.OccurrenceCount)
                .ThenBy(character => character.Name, StringComparer.OrdinalIgnoreCase)
                .First();
            canonical.Aliases = group
                .SelectMany(character => character.Aliases)
                .Where(alias => !string.Equals(alias, canonical.Name, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(alias => alias, StringComparer.OrdinalIgnoreCase)
                .ToList();
            result.Add(canonical);
        }

        return result;
    }

    private static NovelCharacterObservation MergeObservations(IEnumerable<NovelCharacterObservation> observations)
    {
        var list = observations.ToList();
        return new NovelCharacterObservation
        {
            CharacterId = list[0].CharacterId,
            Occurrences = list.Sum(observation => Math.Max(0, observation.Occurrences)),
            MasculineEvidence = list.Sum(observation => Math.Max(0, observation.MasculineEvidence)),
            FeminineEvidence = list.Sum(observation => Math.Max(0, observation.FeminineEvidence)),
            NeutralEvidence = list.Sum(observation => Math.Max(0, observation.NeutralEvidence)),
            PronounEvidence = list
                .SelectMany(observation => observation.PronounEvidence ?? new Dictionary<string, int>())
                .GroupBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key.ToLowerInvariant(), group => group.Sum(pair => Math.Max(0, pair.Value))),
            Descriptions = list
                .SelectMany(observation => observation.Descriptions ?? [])
                .Select(description => NormalizeSingleLine(description, 180))
                .Where(description => description.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaximumDescriptionsPerObservation)
                .ToList()
        };
    }

    private void DiscoverAndMergeCharacters(
        string text,
        IReadOnlyList<string> detectedNames,
        CancellationToken token)
    {
        var candidates = new Dictionary<string, CandidateSignal>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in detectedNames)
        {
            AddCandidate(candidates, name, confidence: 10, occurrences: CountMentions(text, [name]), "editor-detected");
        }

        foreach (Match match in DialogueNamePattern.Matches(text))
        {
            token.ThrowIfCancellationRequested();
            AddCandidate(candidates, match.Groups["name"].Value, confidence: 5, occurrences: 1, "dialogue");
        }

        foreach (Match match in HonorificNamePattern.Matches(text))
        {
            token.ThrowIfCancellationRequested();
            AddCandidate(candidates, match.Groups["name"].Value, confidence: 7, occurrences: 1, "honorific");
        }

        foreach (Match match in ExplicitIdentityNamePattern.Matches(text).Cast<Match>()
                     .Concat(ExplicitAppositionNamePattern.Matches(text).Cast<Match>()))
        {
            token.ThrowIfCancellationRequested();
            var name = NormalizeCandidateName(match.Groups["name"].Value);
            AddCandidate(
                candidates,
                name,
                confidence: 8,
                occurrences: CountMentions(text, [name]),
                "explicit-description");
        }

        foreach (Match match in AliasPattern.Matches(text))
        {
            token.ThrowIfCancellationRequested();
            var primary = NormalizeCandidateName(match.Groups["primary"].Value);
            var alias = NormalizeCandidateName(match.Groups["alias"].Value);
            AddCandidate(
                candidates,
                primary,
                confidence: 9,
                occurrences: CountMentions(text, [primary, alias]),
                "explicit-alias");
        }

        var genericCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in SingleNamePattern.Matches(text))
        {
            token.ThrowIfCancellationRequested();
            var name = NormalizeName(match.Groups["name"].Value);
            if (!IsPlausibleName(name))
            {
                continue;
            }

            genericCounts[name] = genericCounts.TryGetValue(name, out var count) ? count + 1 : 1;
        }

        foreach (var pair in genericCounts
                     .Where(pair => pair.Value >= 2)
                     .OrderByDescending(pair => pair.Value)
                     .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                     .Take(MaximumAutomaticCandidatesPerChapter))
        {
            AddCandidate(candidates, pair.Key, confidence: 2, occurrences: pair.Value, "repeated-name");
        }

        foreach (var candidate in candidates.Values
                     .OrderByDescending(candidate => candidate.Confidence)
                     .ThenByDescending(candidate => candidate.Occurrences)
                     .Take(MaximumAutomaticCandidatesPerChapter))
        {
            if (FindCharacterByNameOrAlias(candidate.Name) is null)
            {
                _document.Characters.Add(CreateCharacter(candidate.Name, candidate.Source));
            }
        }

        foreach (Match match in AliasPattern.Matches(text))
        {
            token.ThrowIfCancellationRequested();
            var primary = NormalizeCandidateName(match.Groups["primary"].Value);
            var alias = NormalizeCandidateName(match.Groups["alias"].Value);
            if (!IsPlausibleName(primary) || !IsPlausibleName(alias)
                || string.Equals(primary, alias, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var character = FindCharacterByNameOrAlias(primary);
            if (character is null)
            {
                if (!candidates.ContainsKey(primary))
                {
                    continue;
                }

                character = CreateCharacter(primary, "explicit-alias");
                _document.Characters.Add(character);
            }

            var aliasOwner = FindCharacterByNameOrAlias(alias);
            if (aliasOwner is not null && !ReferenceEquals(aliasOwner, character))
            {
                MergeCharacterInto(aliasOwner, character);
            }

            if (!character.Aliases.Contains(alias, StringComparer.OrdinalIgnoreCase))
            {
                character.Aliases.Add(alias);
                character.Aliases.Sort(StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    private void MergeCharacterInto(NovelCharacterState source, NovelCharacterState destination)
    {
        if (ReferenceEquals(source, destination))
        {
            return;
        }

        var mergedAliases = destination.Aliases
            .Concat([source.Name])
            .Concat(source.Aliases)
            .Where(alias => !string.Equals(alias, destination.Name, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(alias => alias, StringComparer.OrdinalIgnoreCase)
            .ToList();
        destination.Aliases = mergedAliases;
        if (string.IsNullOrWhiteSpace(destination.ManualGender))
        {
            destination.ManualGender = source.ManualGender;
        }

        if (string.IsNullOrWhiteSpace(destination.ManualDescription))
        {
            destination.ManualDescription = source.ManualDescription;
        }

        if (source.CreatedUtc != default
            && (destination.CreatedUtc == default || source.CreatedUtc < destination.CreatedUtc))
        {
            destination.CreatedUtc = source.CreatedUtc;
        }

        foreach (var chapter in _document.Chapters)
        {
            foreach (var observation in chapter.Observations.Where(
                         observation => string.Equals(
                             observation.CharacterId,
                             source.Id,
                             StringComparison.OrdinalIgnoreCase)))
            {
                observation.CharacterId = destination.Id;
            }

            chapter.Observations = chapter.Observations
                .GroupBy(observation => observation.CharacterId, StringComparer.OrdinalIgnoreCase)
                .Select(group => MergeObservations(group))
                .ToList();
        }

        _document.Characters.Remove(source);
    }

    private List<NovelCharacterObservation> BuildChapterObservations(string text, CancellationToken token)
    {
        var observations = new List<NovelCharacterObservation>();
        var presentCharacters =
            new List<(NovelCharacterState Character, NovelCharacterObservation Observation)>();
        foreach (var character in _document.Characters)
        {
            token.ThrowIfCancellationRequested();
            var occurrences = CountMentions(text, [character.Name, .. character.Aliases]);
            if (occurrences == 0)
            {
                continue;
            }

            var observation = new NovelCharacterObservation
            {
                CharacterId = character.Id,
                Occurrences = occurrences
            };
            observations.Add(observation);
            presentCharacters.Add((character, observation));
        }

        var soleCharacterSentences = BuildSoleCharacterSentenceMap(
            text,
            presentCharacters.Select(item => item.Character).ToList(),
            token);
        foreach (var item in presentCharacters)
        {
            soleCharacterSentences.TryGetValue(item.Character.Id, out var sentences);
            ExtractCharacterEvidence(
                item.Character,
                text,
                item.Observation,
                sentences ?? [],
                token);
        }

        return observations;
    }

    private Dictionary<string, List<string>> BuildSoleCharacterSentenceMap(
        string text,
        IReadOnlyList<NovelCharacterState> presentCharacters,
        CancellationToken token)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var sentence in SentenceSplitPattern.Split(text))
        {
            token.ThrowIfCancellationRequested();
            if (sentence.Length == 0 || sentence.Length > 500)
            {
                continue;
            }

            NovelCharacterState? soleCharacter = null;
            var multipleCharacters = false;
            foreach (var character in presentCharacters)
            {
                if (CountMentions(sentence, [character.Name, .. character.Aliases]) == 0)
                {
                    continue;
                }

                if (soleCharacter is not null)
                {
                    multipleCharacters = true;
                    break;
                }

                soleCharacter = character;
            }

            if (soleCharacter is null || multipleCharacters)
            {
                continue;
            }

            if (!result.TryGetValue(soleCharacter.Id, out var sentences))
            {
                sentences = [];
                result[soleCharacter.Id] = sentences;
            }

            sentences.Add(sentence);
        }

        return result;
    }

    private void ExtractCharacterEvidence(
        NovelCharacterState character,
        string text,
        NovelCharacterObservation observation,
        IReadOnlyList<string> soleCharacterSentences,
        CancellationToken token)
    {
        var terms = new[] { character.Name }.Concat(character.Aliases).ToList();
        foreach (var term in terms)
        {
            token.ThrowIfCancellationRequested();
            var termPattern = BuildLiteralNamePattern(term);

            var titlePattern = new Regex(
                $@"\b(?<title>Mr|Mister|Sir|Lord|King|Prince|Emperor|Duke|Father|Mrs|Miss|Ms|Madam|Lady|Queen|Princess|Empress|Duchess|Mother)\.?\s+{termPattern}(?![\p{{L}}\p{{M}}\p{{N}}_'’-])",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            foreach (Match match in titlePattern.Matches(text))
            {
                var title = match.Groups["title"].Value;
                if (MasculineTitles.Contains(title))
                {
                    observation.MasculineEvidence += 4;
                }
                else if (FeminineTitles.Contains(title))
                {
                    observation.FeminineEvidence += 4;
                }
            }

            var copularPattern = new Regex(
                $@"(?<![\p{{L}}\p{{M}}\p{{N}}_'’-]){termPattern}(?![\p{{L}}\p{{M}}\p{{N}}_'’-])\s+(?:is|was|seems?\s+to\s+be|appears?\s+to\s+be|became)\s+(?<description>[^.!?;\r\n]{{2,140}})",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            foreach (Match match in copularPattern.Matches(text))
            {
                AddDescriptionEvidence(observation, match.Groups["description"].Value);
            }

            var appositionPattern = new Regex(
                $@"(?<![\p{{L}}\p{{M}}\p{{N}}_'’-]){termPattern}(?![\p{{L}}\p{{M}}\p{{N}}_'’-])\s*[:,]\s*(?<description>(?i:{AppositionDescriptorBodyPattern}{RoleTermPattern}\b(?!['’]s\b)))",
                RegexOptions.CultureInvariant);
            foreach (Match match in appositionPattern.Matches(text))
            {
                AddDescriptionEvidence(observation, match.Groups["description"].Value);
            }
        }

        foreach (var sentence in soleCharacterSentences)
        {
            token.ThrowIfCancellationRequested();
            foreach (Match match in PronounPattern.Matches(sentence))
            {
                var pronoun = match.Value.ToLowerInvariant();
                observation.PronounEvidence[pronoun] =
                    observation.PronounEvidence.TryGetValue(pronoun, out var count) ? count + 1 : 1;
            }
        }
    }

    private static void AddDescriptionEvidence(NovelCharacterObservation observation, string rawDescription)
    {
        var description = NormalizeDescription(rawDescription);
        if (description.Length == 0 || !LeadingRoleDescriptionPattern.IsMatch(description))
        {
            return;
        }

        if (LeadingMasculineIdentityPattern.IsMatch(description))
        {
            observation.MasculineEvidence += 4;
        }

        if (LeadingFeminineIdentityPattern.IsMatch(description))
        {
            observation.FeminineEvidence += 4;
        }

        if (LeadingNeutralIdentityPattern.IsMatch(description))
        {
            observation.NeutralEvidence += 5;
        }

        if (observation.Descriptions.Count < MaximumDescriptionsPerObservation
            && !observation.Descriptions.Contains(description, StringComparer.OrdinalIgnoreCase))
        {
            observation.Descriptions.Add(description);
        }
    }

    private void RecalculateAggregates()
    {
        var chaptersByCharacter = _document.Chapters
            .SelectMany(chapter => chapter.Observations.Select(observation => (Chapter: chapter, Observation: observation)))
            .GroupBy(item => item.Observation.CharacterId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var character in _document.Characters)
        {
            if (!chaptersByCharacter.TryGetValue(character.Id, out var appearances))
            {
                ResetAggregateFields(character);
                continue;
            }

            character.OccurrenceCount = appearances.Sum(
                appearance => Math.Max(0, appearance.Observation.Occurrences));
            character.ChapterCount = appearances.Count(
                appearance => appearance.Observation.Occurrences > 0);
            character.MasculineEvidence = appearances.Sum(
                appearance => Math.Max(0, appearance.Observation.MasculineEvidence));
            character.FeminineEvidence = appearances.Sum(
                appearance => Math.Max(0, appearance.Observation.FeminineEvidence));
            character.NeutralEvidence = appearances.Sum(
                appearance => Math.Max(0, appearance.Observation.NeutralEvidence));
            character.PronounEvidence = appearances
                .SelectMany(appearance => appearance.Observation.PronounEvidence)
                .GroupBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key.ToLowerInvariant(),
                    group => group.Sum(pair => Math.Max(0, pair.Value)),
                    StringComparer.OrdinalIgnoreCase);

            var indexedAppearances = appearances
                .Where(appearance => appearance.Observation.Occurrences > 0)
                .OrderBy(appearance => appearance.Chapter.ChapterIndex)
                .ThenBy(appearance => appearance.Chapter.ObservedUtc)
                .ToList();
            character.FirstSeenChapter = indexedAppearances.Count == 0
                ? null
                : indexedAppearances[0].Chapter.ChapterIndex;
            character.LastSeenChapter = indexedAppearances.Count == 0
                ? null
                : indexedAppearances[^1].Chapter.ChapterIndex;
            character.LastSeenChapterTitle = indexedAppearances.Count == 0
                ? string.Empty
                : indexedAppearances[^1].Chapter.ChapterTitle;
            character.LastSeenUtc = indexedAppearances.Count == 0
                ? null
                : indexedAppearances.Max(appearance => appearance.Chapter.ObservedUtc);

            var descriptions = appearances
                .SelectMany(appearance => appearance.Observation.Descriptions.Select(
                    description => new
                    {
                        Text = NormalizeSingleLine(description, 180),
                        appearance.Chapter.ChapterIndex,
                        appearance.Chapter.ObservedUtc
                    }))
                .Where(item => item.Text.Length > 0)
                .ToList();
            character.InferredDescription = descriptions
                .GroupBy(item => item.Text, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count())
                .ThenByDescending(group => group.Max(item => item.ChapterIndex))
                .ThenByDescending(group => group.Max(item => item.ObservedUtc))
                .ThenBy(group => group.Key.Length)
                .Select(group => group.Key)
                .FirstOrDefault() ?? string.Empty;

            var inference = InferGender(
                character.MasculineEvidence,
                character.FeminineEvidence,
                character.NeutralEvidence);
            character.InferredGender = inference.Gender;
            var hasManualGender = !string.IsNullOrWhiteSpace(character.ManualGender);
            character.GenderConfidence = hasManualGender ? 1 : inference.Confidence;
            character.Gender = hasManualGender ? character.ManualGender : character.InferredGender;
            character.Pronouns = GenderPronouns(character.Gender);
            character.Description = string.IsNullOrWhiteSpace(character.ManualDescription)
                ? character.InferredDescription
                : character.ManualDescription;
        }

        _document.Characters = _document.Characters
            .OrderByDescending(character => character.OccurrenceCount)
            .ThenByDescending(character => character.ChapterCount)
            .ThenBy(character => character.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _document.Chapters = _document.Chapters
            .OrderBy(chapter => chapter.ChapterIndex)
            .ThenBy(chapter => chapter.ChapterTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void ResetAggregateFields(NovelCharacterState character)
    {
        character.OccurrenceCount = 0;
        character.ChapterCount = 0;
        character.FirstSeenChapter = null;
        character.LastSeenChapter = null;
        character.LastSeenChapterTitle = string.Empty;
        character.LastSeenUtc = null;
        character.MasculineEvidence = 0;
        character.FeminineEvidence = 0;
        character.NeutralEvidence = 0;
        character.PronounEvidence = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        character.InferredGender = "unknown";
        var hasManualGender = !string.IsNullOrWhiteSpace(character.ManualGender);
        character.GenderConfidence = hasManualGender ? 1 : 0;
        character.Gender = hasManualGender ? character.ManualGender : "unknown";
        character.Pronouns = GenderPronouns(character.Gender);
        character.InferredDescription = string.Empty;
        character.Description = string.IsNullOrWhiteSpace(character.ManualDescription)
            ? string.Empty
            : character.ManualDescription;
    }

    private async Task PersistLockedAsync(CancellationToken token)
    {
        if (!_dirty)
        {
            return;
        }

        token.ThrowIfCancellationRequested();
        var folder = Path.GetDirectoryName(FilePath)
            ?? throw new InvalidOperationException("The character directory has no parent folder.");
        Directory.CreateDirectory(folder);
        var json = JsonSerializer.Serialize(_document, JsonOptions);
        await WriteAtomicTextFileAsync(
            FilePath,
            json,
            createBackup: !_preserveExistingBackupOnNextSave,
            token);
        _preserveExistingBackupOnNextSave = false;

        token.ThrowIfCancellationRequested();
        var markdown = BuildMarkdownDocument();
        await WriteAtomicTextFileAsync(MarkdownPath, markdown, createBackup: false, token);
        _dirty = false;
    }

    private async Task WriteAtomicTextFileAsync(
        string path,
        string content,
        bool createBackup,
        CancellationToken token)
    {
        var folder = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("The character directory has no parent folder.");
        var tempPath = Path.Combine(folder, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                             tempPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             bufferSize: 16 * 1024,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await using var writer = new StreamWriter(
                    stream,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    bufferSize: 16 * 1024,
                    leaveOpen: true);
                await writer.WriteAsync(content.AsMemory(), token);
                await writer.FlushAsync(token);
                await stream.FlushAsync(token);
            }

            token.ThrowIfCancellationRequested();
            if (createBackup && File.Exists(path))
            {
                File.Copy(path, _backupPath, overwrite: true);
            }

            token.ThrowIfCancellationRequested();
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
            }
        }
    }

    private string BuildMarkdownDocument()
    {
        var builder = new StringBuilder();
        builder.Append("# Kiskadee character directory — ")
            .AppendLine(EscapeMarkdown(_document.NovelSlug));
        builder.AppendLine();
        builder.AppendLine(
            "> Updated automatically as chapters are processed. Occurrence counts are sorted from highest to lowest. Edit the `manualGender` or `manualDescription` fields in the JSON file only while Kiskadee is stopped.");
        builder.AppendLine();
        builder.Append("- Last updated: ")
            .AppendLine(_document.UpdatedUtc.ToString("u", CultureInfo.InvariantCulture));
        builder.Append("- Observed chapters: ")
            .AppendLine(_document.Chapters.Count.ToString("N0", CultureInfo.InvariantCulture));
        builder.Append("- Characters: ")
            .AppendLine(_document.Characters.Count.ToString("N0", CultureInfo.InvariantCulture));
        builder.AppendLine();
        builder.AppendLine("| Character | Gender | Confidence | Pronouns | Evidence M/F/N | Occurrences | Chapters | Description |");
        builder.AppendLine("|---|---|---:|---|---:|---:|---:|---|");

        foreach (var character in _document.Characters
                     .OrderByDescending(character => character.OccurrenceCount)
                     .ThenByDescending(character => character.ChapterCount)
                     .ThenBy(character => character.Name, StringComparer.OrdinalIgnoreCase))
        {
            var aliases = character.Aliases.Count == 0
                ? string.Empty
                : $" (aliases: {string.Join(", ", character.Aliases)})";
            builder.Append("| ")
                .Append(EscapeMarkdown(character.Name + aliases))
                .Append(" | ")
                .Append(EscapeMarkdown(character.Gender))
                .Append(" | ")
                .Append(character.GenderConfidence.ToString("P0", CultureInfo.InvariantCulture))
                .Append(" | ")
                .Append(EscapeMarkdown(string.Join('/', character.Pronouns)))
                .Append(" | ")
                .Append(character.MasculineEvidence.ToString("N0", CultureInfo.InvariantCulture))
                .Append('/')
                .Append(character.FeminineEvidence.ToString("N0", CultureInfo.InvariantCulture))
                .Append('/')
                .Append(character.NeutralEvidence.ToString("N0", CultureInfo.InvariantCulture))
                .Append(" | ")
                .Append(character.OccurrenceCount.ToString("N0", CultureInfo.InvariantCulture))
                .Append(" | ")
                .Append(character.ChapterCount.ToString("N0", CultureInfo.InvariantCulture))
                .Append(" | ")
                .Append(EscapeMarkdown(character.Description))
                .AppendLine(" |");
        }

        builder.AppendLine();
        builder.AppendLine(
            "_Pronouns found near a name are retained as evidence in JSON, but Kiskadee infers gender only from stronger descriptions and titles._");
        return builder.ToString();
    }

    private static string EscapeMarkdown(string? value)
    {
        return NormalizeSingleLine(value, 300)
            .Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("|", @"\|", StringComparison.Ordinal);
    }

    private NovelCharacterChapterState? FindChapter(int chapterIndex, string chapterTitle)
    {
        if (chapterIndex > 0)
        {
            return _document.Chapters.FirstOrDefault(chapter => chapter.ChapterIndex == chapterIndex);
        }

        var normalizedTitle = NormalizeSingleLine(chapterTitle, 180);
        return _document.Chapters.FirstOrDefault(
            chapter => chapter.ChapterIndex == chapterIndex
                && string.Equals(chapter.ChapterTitle, normalizedTitle, StringComparison.OrdinalIgnoreCase));
    }

    private NovelCharacterState? FindCharacterById(string id)
    {
        return _document.Characters.FirstOrDefault(
            character => string.Equals(character.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private NovelCharacterState? FindCharacterByNameOrAlias(string name)
    {
        return _document.Characters.FirstOrDefault(
            character => string.Equals(character.Name, name, StringComparison.OrdinalIgnoreCase)
                || character.Aliases.Contains(name, StringComparer.OrdinalIgnoreCase));
    }

    private static NovelCharacterState CreateCharacter(string name, string source)
    {
        return new NovelCharacterState
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = NormalizeName(name),
            Source = source,
            CreatedUtc = DateTimeOffset.UtcNow
        };
    }

    private static NovelCharacterProfile CreateProfile(NovelCharacterState character)
    {
        return new NovelCharacterProfile(
            character.Id,
            character.Name,
            character.Aliases.ToList(),
            character.Gender,
            character.GenderConfidence,
            character.Pronouns.ToList(),
            character.Description,
            character.OccurrenceCount,
            character.ChapterCount,
            character.FirstSeenChapter,
            character.LastSeenChapter,
            character.LastSeenChapterTitle,
            new Dictionary<string, int>(character.PronounEvidence, StringComparer.OrdinalIgnoreCase),
            character.MasculineEvidence,
            character.FeminineEvidence,
            character.NeutralEvidence);
    }

    private static string FormatContextLine(NovelCharacterProfile profile, bool current)
    {
        var builder = new StringBuilder();
        builder.Append("- ").Append(profile.Name);
        if (profile.Aliases.Count > 0)
        {
            builder.Append(" (aliases: ").Append(string.Join(", ", profile.Aliases.Take(4))).Append(')');
        }

        builder.Append(" — ");
        if (profile.Gender is "male" or "female" or "nonbinary")
        {
            builder.Append(profile.Gender)
                .Append(" (")
                .Append(profile.GenderConfidence.ToString("P0", CultureInfo.InvariantCulture))
                .Append(" confidence)");
            if (profile.Pronouns.Count > 0)
            {
                builder.Append("; pronouns ").Append(string.Join('/', profile.Pronouns));
            }
        }
        else
        {
            builder.Append(profile.Gender == "conflicted"
                ? "gender evidence conflicted"
                : "gender unknown");
        }

        builder.Append("; ")
            .Append(profile.OccurrenceCount.ToString("N0", CultureInfo.InvariantCulture))
            .Append(" occurrence")
            .Append(profile.OccurrenceCount == 1 ? string.Empty : "s")
            .Append(" across ")
            .Append(profile.ChapterCount.ToString("N0", CultureInfo.InvariantCulture))
            .Append(" chapter")
            .Append(profile.ChapterCount == 1 ? string.Empty : "s");
        if (current)
        {
            builder.Append("; present in this passage");
        }

        if (!string.IsNullOrWhiteSpace(profile.Description))
        {
            builder.Append("; description: ").Append(profile.Description);
        }

        return builder.ToString();
    }

    private static (string Gender, double Confidence) InferGender(int masculine, int feminine, int neutral)
    {
        var scores = new[]
        {
            (Gender: "male", Score: Math.Max(0, masculine)),
            (Gender: "female", Score: Math.Max(0, feminine)),
            (Gender: "nonbinary", Score: Math.Max(0, neutral))
        }.OrderByDescending(item => item.Score).ToArray();
        var winner = scores[0];
        var runnerUp = scores[1];
        var total = scores.Sum(item => item.Score);
        if (winner.Score < 3 || winner.Score - runnerUp.Score < 2)
        {
            return (total > 0 ? "conflicted" : "unknown", 0);
        }

        var confidence = Math.Round((double)winner.Score / Math.Max(1, total), 3);
        return confidence >= 0.67
            ? (winner.Gender, confidence)
            : ("conflicted", 0);
    }

    private static List<string> GenderPronouns(string? gender)
    {
        return gender?.Trim().ToLowerInvariant() switch
        {
            "male" => ["he", "him", "his"],
            "female" => ["she", "her", "hers"],
            "nonbinary" => ["they", "them", "their"],
            _ => []
        };
    }

    private static string NormalizeManualGender(string? gender)
    {
        return gender?.Trim().ToLowerInvariant() switch
        {
            "male" or "man" or "boy" => "male",
            "female" or "woman" or "girl" => "female",
            "nonbinary" or "non-binary" or "gender-neutral" => "nonbinary",
            _ => string.Empty
        };
    }

    private static void AddCandidate(
        IDictionary<string, CandidateSignal> candidates,
        string rawName,
        int confidence,
        int occurrences,
        string source)
    {
        var name = NormalizeCandidateName(rawName);
        if (!IsPlausibleName(name))
        {
            return;
        }

        if (candidates.TryGetValue(name, out var existing))
        {
            candidates[name] = existing with
            {
                Confidence = Math.Max(existing.Confidence, confidence),
                Occurrences = Math.Max(existing.Occurrences, occurrences),
                Source = existing.Confidence >= confidence ? existing.Source : source
            };
            return;
        }

        candidates[name] = new CandidateSignal(name, confidence, Math.Max(0, occurrences), source);
    }

    private static IReadOnlyList<string> NormalizeDetectedNames(IEnumerable<string>? names)
    {
        return (names ?? [])
            .Select(NormalizeName)
            .Where(IsPlausibleName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string NormalizeName(string? value)
    {
        var normalized = (value ?? string.Empty)
            .Normalize(NormalizationForm.FormKC)
            .Replace('’', '\'')
            .Trim(' ', '\t', '\r', '\n', '\'', '"', '.', ',', ';', ':', '!', '?', '(', ')', '[', ']');
        return Regex.Replace(normalized, @"\s+", " ", RegexOptions.CultureInvariant);
    }

    private static string NormalizeCandidateName(string? value)
    {
        var name = NormalizeName(value);
        if (IsPlausibleName(name))
        {
            return name;
        }

        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (parts.Count > 1 && NameStopWords.Contains(parts[0]))
        {
            parts.RemoveAt(0);
        }

        var salvaged = string.Join(' ', parts);
        return IsPlausibleName(salvaged) ? salvaged : name;
    }

    private static bool IsPlausibleName(string value)
    {
        if (value.Length is < 2 or > 80 || NameStopWords.Contains(value) || !value.Any(char.IsLetter))
        {
            return false;
        }

        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 5 || parts.Any(part => NameStopWords.Contains(part)))
        {
            return false;
        }

        return value.All(character =>
            char.IsLetter(character)
            || CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark
            || character is ' ' or '\'' or '-' or '’');
    }

    private int CountMentions(string text, IEnumerable<string> names)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var spans = new List<(int Start, int End)>();
        foreach (var name in names
                     .Select(NormalizeName)
                     .Where(IsPlausibleName)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(name => name.Length))
        {
            if (!text.Contains(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!_mentionPatternCache.TryGetValue(name, out var pattern))
            {
                pattern = new Regex(
                    $@"(?<![\p{{L}}\p{{M}}\p{{N}}_'’-]){BuildLiteralNamePattern(name)}(?![\p{{L}}\p{{M}}\p{{N}}_'’-])",
                    RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
                _mentionPatternCache[name] = pattern;
            }

            spans.AddRange(pattern.Matches(text).Select(match => (match.Index, match.Index + match.Length)));
        }

        if (spans.Count < 2)
        {
            return spans.Count;
        }

        var ordered = spans.OrderBy(span => span.Start).ThenByDescending(span => span.End).ToList();
        var count = 0;
        var coveredUntil = -1;
        foreach (var span in ordered)
        {
            if (span.Start < coveredUntil)
            {
                coveredUntil = Math.Max(coveredUntil, span.End);
                continue;
            }

            count++;
            coveredUntil = span.End;
        }

        return count;
    }

    private static string BuildLiteralNamePattern(string name)
    {
        return string.Join(@"\s+", NormalizeName(name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
    }

    private static string NormalizeDescription(string? value)
    {
        var description = NormalizeSingleLine(value, 180);
        var split = Regex.Split(
            description,
            @"\s+(?:but|while|although|because|when|who)\s+|[,;]",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        description = split.FirstOrDefault()?.Trim(' ', '.', ',', ';', ':', '!', '?', '"', '\'') ?? string.Empty;
        var words = description.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 18)
        {
            description = string.Join(' ', words.Take(18));
        }

        return NormalizeSingleLine(description, 180);
    }

    private static string NormalizeSingleLine(string? value, int maximumLength)
    {
        var normalized = Regex.Replace(
                (value ?? string.Empty).Normalize(NormalizationForm.FormKC),
                @"\s+",
                " ",
                RegexOptions.CultureInvariant)
            .Trim();
        return normalized.Length <= maximumLength ? normalized : normalized[..maximumLength].TrimEnd();
    }

    private static string ComputeObservationHash(string text, IEnumerable<string> detectedNames)
    {
        var hashInput = string.Join('\n', detectedNames.OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
            + "\n---\n"
            + (text ?? string.Empty).Normalize(NormalizationForm.FormKC);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput)));
    }

    private static string GetChapterIdentity(NovelCharacterChapterState chapter)
    {
        return chapter.ChapterIndex > 0
            ? chapter.ChapterIndex.ToString(CultureInfo.InvariantCulture)
            : $"title:{chapter.ChapterTitle}";
    }

    private static string SanitizeFilePart(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var builder = new StringBuilder();
        foreach (var character in value.Trim())
        {
            builder.Append(invalid.Contains(character) || char.IsControl(character) ? '-' : character);
        }

        var result = Regex.Replace(builder.ToString(), @"\s+", "-", RegexOptions.CultureInvariant)
            .Trim(' ', '.', '-');
        if (result.Length == 0)
        {
            result = "novel";
        }

        return result.Length <= 100 ? result : result[..100];
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private sealed record CandidateSignal(string Name, int Confidence, int Occurrences, string Source);
}

internal sealed record NovelCharacterDirectoryUpdateResult(
    bool Changed,
    int NewCharacters,
    int TotalCharacters,
    IReadOnlyList<string> ChapterCharacters,
    string DirectoryPath);

internal sealed record NovelCharacterProfile(
    string Id,
    string Name,
    IReadOnlyList<string> Aliases,
    string Gender,
    double GenderConfidence,
    IReadOnlyList<string> Pronouns,
    string Description,
    int OccurrenceCount,
    int ChapterCount,
    int? FirstSeenChapter,
    int? LastSeenChapter,
    string LastSeenChapterTitle,
    IReadOnlyDictionary<string, int> PronounEvidence,
    int MasculineEvidence,
    int FeminineEvidence,
    int NeutralEvidence);

internal sealed class NovelCharacterDirectoryDocument
{
    public NovelCharacterDirectoryDocument()
    {
    }

    public int SchemaVersion { get; set; } = 1;
    public string NovelSlug { get; set; } = string.Empty;
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public List<NovelCharacterState> Characters { get; set; } = [];
    public List<NovelCharacterChapterState> Chapters { get; set; } = [];
}

internal sealed class NovelCharacterState
{
    public NovelCharacterState()
    {
    }

    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<string> Aliases { get; set; } = [];
    public string Source { get; set; } = "automatic";
    public DateTimeOffset CreatedUtc { get; set; }
    public int OccurrenceCount { get; set; }
    public int ChapterCount { get; set; }
    public int? FirstSeenChapter { get; set; }
    public int? LastSeenChapter { get; set; }
    public string LastSeenChapterTitle { get; set; } = string.Empty;
    public DateTimeOffset? LastSeenUtc { get; set; }
    public string Gender { get; set; } = "unknown";
    public string InferredGender { get; set; } = "unknown";
    public string ManualGender { get; set; } = string.Empty;
    public double GenderConfidence { get; set; }
    public List<string> Pronouns { get; set; } = [];
    public int MasculineEvidence { get; set; }
    public int FeminineEvidence { get; set; }
    public int NeutralEvidence { get; set; }
    public Dictionary<string, int> PronounEvidence { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Description { get; set; } = string.Empty;
    public string InferredDescription { get; set; } = string.Empty;
    public string ManualDescription { get; set; } = string.Empty;
}

internal sealed class NovelCharacterChapterState
{
    public NovelCharacterChapterState()
    {
    }

    public int ChapterIndex { get; set; }
    public string ChapterTitle { get; set; } = string.Empty;
    public string ContentHash { get; set; } = string.Empty;
    public DateTimeOffset ObservedUtc { get; set; }
    public List<NovelCharacterObservation> Observations { get; set; } = [];
}

internal sealed class NovelCharacterObservation
{
    public NovelCharacterObservation()
    {
    }

    public string CharacterId { get; set; } = string.Empty;
    public int Occurrences { get; set; }
    public int MasculineEvidence { get; set; }
    public int FeminineEvidence { get; set; }
    public int NeutralEvidence { get; set; }
    public Dictionary<string, int> PronounEvidence { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Descriptions { get; set; } = [];
}
