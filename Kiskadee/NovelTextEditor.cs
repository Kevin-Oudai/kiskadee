using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Kiskadee;

internal static class NovelTextEditor
{
    private static readonly Regex CandidateNamePattern = new(@"\b[A-Z][a-z]{2,}(?:[-'][A-Z][a-z]{2,})?\b", RegexOptions.CultureInvariant);
    private static readonly Regex DialogueNamePattern = new(@"\b(?<name>[A-Z][a-z]{2,}(?:[-'][A-Z][a-z]{2,})?)\s+(?:said|asked|replied|answered|whispered|shouted|muttered|called|sighed|laughed|snorted|continued)\b", RegexOptions.CultureInvariant);
    private static readonly Regex DuplicateWordPattern = new(@"\b(?<word>[A-Za-z]{2,})\s+\k<word>\b", RegexOptions.CultureInvariant);

    private static readonly HashSet<string> NameStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "About", "Above", "After", "Again", "Against", "Almost", "Along", "Already", "Also", "Although",
        "Always", "Among", "Another", "Because", "Before", "Behind", "Below", "Between", "Chapter",
        "Could", "Every", "First", "From", "Great", "However", "Inside", "Instead", "Just", "Last",
        "Later", "Like", "Little", "Long", "Many", "Maybe", "More", "Most", "Much", "Never", "Next",
        "Nothing", "Once", "Only", "Other", "Outside", "Over", "Perhaps", "Really", "Several", "Since",
        "Still", "Such", "That", "Then", "There", "These", "They", "This", "Those", "Though", "Through",
        "Under", "Until", "Upon", "Very", "When", "Where", "While", "With", "Without", "Would",
        "The", "And", "But", "For", "Nor", "Yet", "One", "Two", "Three", "All", "Any", "Both",
        "Each", "Either", "Enough", "Everyone", "Everything", "Few", "Here", "Nobody", "None", "Now",
        "Someone", "Something", "Somewhere", "Else", "Today", "Tomorrow", "Tonight", "Together",
        "Who", "Whom", "Whose", "Why", "How", "Yes", "Yesterday", "You", "Your", "Our", "Ours",
        "Them", "Their", "Theirs"
    };

    private static readonly IReadOnlyDictionary<string, string> CommonLowercaseFixes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["i"] = "I",
            ["dont"] = "don't",
            ["doesnt"] = "doesn't",
            ["didnt"] = "didn't",
            ["cant"] = "can't",
            ["wont"] = "won't",
            ["couldnt"] = "couldn't",
            ["shouldnt"] = "shouldn't",
            ["wouldnt"] = "wouldn't",
            ["isnt"] = "isn't",
            ["arent"] = "aren't",
            ["wasnt"] = "wasn't",
            ["werent"] = "weren't",
            ["hasnt"] = "hasn't",
            ["havent"] = "haven't",
            ["hadnt"] = "hadn't",
            ["youre"] = "you're",
            ["youve"] = "you've",
            ["theyre"] = "they're",
            ["weve"] = "we've",
            ["thats"] = "that's",
            ["theres"] = "there's",
            ["whats"] = "what's"
        };

    public static EditorCleanupResult Clean(string text)
    {
        var source = text ?? string.Empty;
        var characterNames = DetectCharacterNames(source);
        var cleaned = NormalizeEditorText(source);
        cleaned = RepairWrappedLines(cleaned);
        cleaned = ApplyCommonSpellingFixes(cleaned);
        cleaned = RemoveDuplicateWords(cleaned);
        cleaned = NormalizePunctuationSpacing(cleaned);
        cleaned = CapitalizeSentenceStarts(cleaned);
        cleaned = Regex.Replace(cleaned, @"[ \t]{2,}", " ", RegexOptions.CultureInvariant);
        cleaned = Regex.Replace(cleaned, @"(?:\r?\n){3,}", $"{Environment.NewLine}{Environment.NewLine}", RegexOptions.CultureInvariant);
        cleaned = cleaned.Trim();

        return new EditorCleanupResult(
            string.IsNullOrWhiteSpace(cleaned) ? source.Trim() : cleaned,
            characterNames);
    }

    public static IReadOnlyList<string> DetectCharacterNames(string text)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in CandidateNamePattern.Matches(text ?? string.Empty))
        {
            AddNameCandidate(counts, match.Value, weight: 1);
        }

        foreach (Match match in DialogueNamePattern.Matches(text ?? string.Empty))
        {
            AddNameCandidate(counts, match.Groups["name"].Value, weight: 3);
        }

        return counts
            .Where(pair => pair.Value >= 2)
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Take(24)
            .Select(pair => pair.Key)
            .ToList();
    }

    private static void AddNameCandidate(IDictionary<string, int> counts, string value, int weight)
    {
        var name = value.Trim(' ', '\'', '"', '.', ',', ';', ':', '!', '?');
        if (name.Length < 3 || NameStopWords.Contains(name))
        {
            return;
        }

        counts[name] = counts.TryGetValue(name, out var count) ? count + weight : weight;
    }

    private static string NormalizeEditorText(string text)
    {
        text = WebUtility.HtmlDecode(text ?? string.Empty).Normalize(NormalizationForm.FormKC);
        text = text.Replace("**", string.Empty);
        text = Regex.Replace(text, @"[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]", " ", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"[\u00AD\u200B-\u200F\u202A-\u202E\u2060-\u206F\uFEFF]", string.Empty, RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"[\u2018\u2019\u201A\u201B]", "'", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"[\u201C\u201D\u201E\u201F]", "\"", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"\u2026|\.{3,}", ". ", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"[\u2010-\u2015\u2212]", " - ", RegexOptions.CultureInvariant);
        return text;
    }

    private static string RepairWrappedLines(string text)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (!normalized.Contains('\n'))
        {
            return normalized;
        }

        var output = new StringBuilder();
        foreach (var rawLine in normalized.Split('\n'))
        {
            var line = Regex.Replace(rawLine.Trim(), @"[ \t]+", " ", RegexOptions.CultureInvariant);
            if (line.Length == 0)
            {
                if (output.Length > 0 && !EndsWithParagraphBreak(output))
                {
                    output.AppendLine();
                    output.AppendLine();
                }

                continue;
            }

            if (output.Length == 0 || EndsWithParagraphBreak(output))
            {
                output.Append(line);
                continue;
            }

            output.Append(ShouldJoinWithSpace(output, line) ? ' ' : Environment.NewLine);
            output.Append(line);
        }

        return output.ToString();
    }

    private static bool ShouldJoinWithSpace(StringBuilder output, string nextLine)
    {
        var previous = LastNonWhiteSpace(output);
        if (previous == '\0')
        {
            return false;
        }

        if (".!?\"')]}".IndexOf(previous) >= 0)
        {
            return char.IsLower(nextLine[0]) || nextLine[0] is '"' or '\'';
        }

        return true;
    }

    private static bool EndsWithParagraphBreak(StringBuilder output)
    {
        if (output.Length < Environment.NewLine.Length * 2)
        {
            return false;
        }

        return output.ToString(output.Length - Environment.NewLine.Length * 2, Environment.NewLine.Length * 2)
            == Environment.NewLine + Environment.NewLine;
    }

    private static char LastNonWhiteSpace(StringBuilder output)
    {
        for (var i = output.Length - 1; i >= 0; i--)
        {
            if (!char.IsWhiteSpace(output[i]))
            {
                return output[i];
            }
        }

        return '\0';
    }

    private static string ApplyCommonSpellingFixes(string text)
    {
        foreach (var fix in CommonLowercaseFixes)
        {
            text = Regex.Replace(
                text,
                $@"\b{Regex.Escape(fix.Key)}\b",
                fix.Value,
                RegexOptions.CultureInvariant);
        }

        return text;
    }

    private static string RemoveDuplicateWords(string text)
    {
        return DuplicateWordPattern.Replace(text, "${word}");
    }

    private static string NormalizePunctuationSpacing(string text)
    {
        text = Regex.Replace(text, @"\s+([,.;:!?])", "$1", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"([,;:!?])(?=\S)", "$1 ", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"([.!?])(?=[A-Za-z0-9])", "$1 ", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"([({\[])\s+", "$1", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"\s+([)}\]])", "$1", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"(^|\s)""\s+", @"$1""", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"\s+'\s*(s|t|re|ve|ll|d|m)\b", "'$1", RegexOptions.CultureInvariant);
        return text;
    }

    private static string CapitalizeSentenceStarts(string text)
    {
        var builder = new StringBuilder(text.Length);
        var sentenceStart = true;

        foreach (var current in text)
        {
            if (sentenceStart && char.IsLetter(current))
            {
                builder.Append(char.ToUpperInvariant(current));
                sentenceStart = false;
                continue;
            }

            builder.Append(current);

            if (current is '.' or '!' or '?')
            {
                sentenceStart = true;
            }
            else if (!char.IsWhiteSpace(current) && current is not '"' and not '\'' and not ')' and not ']' and not '}')
            {
                sentenceStart = false;
            }
        }

        return builder.ToString();
    }
}

internal sealed record EditorCleanupResult(string Text, IReadOnlyList<string> CharacterNames);
