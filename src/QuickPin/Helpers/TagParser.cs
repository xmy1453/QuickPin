using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace QuickPin.Helpers;

public sealed record ParsedTodoInput(string CleanContent, string Note, int Priority, string TagsRaw);

public static partial class TagParser
{
    [GeneratedRegex(@"(?<!\S)#([\p{L}\p{N}_\-\u4e00-\u9fa5]{1,24})", RegexOptions.Compiled)]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"^(!|！)\s*|\s+(!|！)$", RegexOptions.Compiled)]
    private static partial Regex PriorityRegex();

    // Matches a huge variety of list prefixes at start of a line:
    // - Checkboxes: - [ ], * [x], [ ], [x]
    // - Dotted / nested numbers: 1., 1.2., 1.2.3, 01.
    // - Numbers with punctuation: 1), (1), 1、, 1：
    // - Letters & dotted letters: a., a.b., A.B., a), (a), a、
    // - Repeated symbol patterns: *.*., **., *., #.#., #. (never matching bare #tag!)
    // - Chinese numerals: 一、, 二、, （一）
    // - Bullets: -, *, •, ·, ▪, ◦, □, ○, ✓, ☑, —, –, >  followed by whitespace
    // - Pipe prefix: |, | , ||
    // - Hash heading/list: "# " followed by whitespace
    [GeneratedRegex(
        @"^(?:\s*(?:[-*+•·▪◦□○✓☑—–]\s+)?\[[ xX✓]?\]\s+|\s*(?:[\*]+(?:\.[\*]+)*\.?)\s+|\s*(?:#+(?:\.#+)+\.?)\s+|\s*#\.\s*|\s*#\s+|\s*\|+(?:\.\|+)*\s*|\s*\d+(?:\.\d+)*[\.\)、:：]\s*|\s*[\(（]\d+[\)）]\s*|\s*[a-zA-Z](?:\.[a-zA-Z])+[\.\)、]?\s*|\s*[a-zA-Z][\.\)、]\s*|\s*[\(（][a-zA-Z][\)）]\s*|\s*[一二三四五六七八九十]+[、\.\)]\s*|\s*[\(（][一二三四五六七八九十]+[\)）]\s*|\s*[-*+•·▪◦□○✓☑—–>]\s+)",
        RegexOptions.Compiled)]
    private static partial Regex ListPrefixRegex();

    // Matches inline repeated list markers inside a single line, e.g. "1. 任务一 2. 任务二", "a. A b. B", "| A | B"
    [GeneratedRegex(
        @"(?:^|\s+)(?:\d+(?:\.\d+)*[\.\)、]|[a-zA-Z](?:\.[a-zA-Z])*[\.\)]|[\*]+(?:\.[\*]+)+\.?|#+(?:\.#+)+\.?|\|+)\s*",
        RegexOptions.Compiled)]
    private static partial Regex InlineListMarkerRegex();

    public static ParsedTodoInput Parse(string rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return new ParsedTodoInput(string.Empty, string.Empty, 0, string.Empty);

        var normalized = rawInput.Replace("\r\n", "\n").Replace("\r", "\n");
        var lines = normalized.Split('\n');
        var firstLine = lines[0].Trim();
        var note = lines.Length > 1
            ? string.Join("\n", lines.Skip(1)).Trim()
            : string.Empty;

        var priority = 0;
        if (PriorityRegex().IsMatch(firstLine))
        {
            priority = 1;
            firstLine = PriorityRegex().Replace(firstLine, " ").Trim();
        }

        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var clean = TagRegex().Replace(firstLine, match =>
        {
            var tag = match.Groups[1].Value.Trim();
            if (!string.IsNullOrEmpty(tag) && seen.Add(tag))
            {
                tags.Add(tag);
            }
            return string.Empty;
        });

        clean = Regex.Replace(clean, @"\s{2,}", " ").Trim();

        // If user entered only tags (e.g. "#work"), keep the original line as content so it's not blank.
        if (string.IsNullOrEmpty(clean))
        {
            clean = firstLine;
        }

        return new ParsedTodoInput(clean, note, priority, string.Join(",", tags));
    }

    /// <summary>
    /// Detects whether input represents a batch sequence of todo items using common prefixes
    /// (e.g. 1. / 2. / 1.2. / a. / b. / a.b. / *.*. / #.#. / - / * / • / - [ ] / 一、)
    /// and returns parsed items in original display order. Returns a single item if not a batch list.
    /// </summary>
    public static List<ParsedTodoInput> ParseBatch(string rawInput)
    {
        var results = new List<ParsedTodoInput>();
        if (string.IsNullOrWhiteSpace(rawInput))
            return results;

        var normalized = rawInput.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
        var rawLines = normalized.Split('\n')
            .Select(l => l.TrimEnd())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        // Case 1: Multi-line input where >= 2 lines carry recognizable list prefixes
        if (rawLines.Count >= 2)
        {
            var matchedPrefixCount = rawLines.Count(l => ListPrefixRegex().IsMatch(l));
            if (matchedPrefixCount >= 2)
            {
                var currentBody = new List<string>();

                void FlushCurrent()
                {
                    if (currentBody.Count == 0) return;
                    var combined = string.Join("\n", currentBody);
                    var parsed = Parse(combined);
                    if (!string.IsNullOrWhiteSpace(parsed.CleanContent))
                        results.Add(parsed);
                    currentBody.Clear();
                }

                foreach (var line in rawLines)
                {
                    var trimmed = line.Trim();
                    var m = ListPrefixRegex().Match(trimmed);
                    if (m.Success)
                    {
                        FlushCurrent();
                        var stripped = trimmed[m.Length..].Trim();
                        if (!string.IsNullOrEmpty(stripped))
                        {
                            currentBody.Add(stripped);
                        }
                    }
                    else if (currentBody.Count > 0 && (line.StartsWith("  ") || line.StartsWith('\t')))
                    {
                        // Indented continuation line attaches as a note on the previous todo
                        currentBody.Add(trimmed);
                    }
                    else
                    {
                        // Plain non-indented line in a batch list becomes its own todo
                        FlushCurrent();
                        currentBody.Add(trimmed);
                    }
                }

                FlushCurrent();
                if (results.Count >= 2)
                    return results;

                results.Clear();
            }
        }

        // Case 2: Single-line inline sequence like "1. 买菜 2. 做饭 3. 洗碗" or "a. 任务A b. 任务B"
        if (rawLines.Count == 1)
        {
            var line = rawLines[0].Trim();
            var matches = InlineListMarkerRegex().Matches(line);
            if (matches.Count >= 2 && matches[0].Index == 0)
            {
                var inlineItems = new List<ParsedTodoInput>();
                for (var i = 0; i < matches.Count; i++)
                {
                    var start = matches[i].Index + matches[i].Length;
                    var end = i + 1 < matches.Count ? matches[i + 1].Index : line.Length;
                    if (end <= start) continue;
                    var segment = line[start..end].Trim();
                    if (string.IsNullOrWhiteSpace(segment)) continue;
                    var parsed = Parse(segment);
                    if (!string.IsNullOrWhiteSpace(parsed.CleanContent))
                        inlineItems.Add(parsed);
                }

                if (inlineItems.Count >= 2)
                    return inlineItems;
            }
        }

        // Fallback: single todo (strips single leading prefix if user pasted just one prefixed item)
        var single = normalized;
        if (rawLines.Count == 1)
        {
            var m = ListPrefixRegex().Match(single);
            if (m.Success)
            {
                var stripped = single[m.Length..].Trim();
                if (!string.IsNullOrEmpty(stripped))
                    single = stripped;
            }
        }

        var singleParsed = Parse(single);
        if (!string.IsNullOrWhiteSpace(singleParsed.CleanContent))
            results.Add(singleParsed);
        return results;
    }

    /// <summary>
    /// Parses arbitrary multi-line memo/file text for the large Batch Import dialog.
    /// Uses smart list-prefix recognition first; when <paramref name="splitPlainLines"/> is true,
    /// plain non-empty lines without prefixes are also split into individual todos.
    /// </summary>
    public static List<ParsedTodoInput> ParseImportText(string rawInput, bool splitPlainLines = true)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return new List<ParsedTodoInput>();

        var smart = ParseBatch(rawInput);
        if (smart.Count >= 2 || !splitPlainLines)
            return smart;

        var lines = rawInput.Replace("\r\n", "\n").Replace("\r", "\n")
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        if (lines.Count < 2)
            return smart;

        var parsed = new List<ParsedTodoInput>(lines.Count);
        foreach (var line in lines)
        {
            var m = ListPrefixRegex().Match(line);
            var cleanLine = m.Success ? line[m.Length..].Trim() : line;
            if (string.IsNullOrWhiteSpace(cleanLine)) continue;
            var item = Parse(cleanLine);
            if (!string.IsNullOrWhiteSpace(item.CleanContent))
                parsed.Add(item);
        }
        return parsed;
    }

    public static bool IsUrl(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.Trim();
        if (trimmed.Contains('\n') || trimmed.Contains(' ') || trimmed.Length > 2048)
            return false;

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}
