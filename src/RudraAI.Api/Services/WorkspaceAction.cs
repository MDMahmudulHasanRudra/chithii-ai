using System.Text.RegularExpressions;

namespace RudraAI.Api.Services;

/// <summary>
/// One action emitted by the coding model. The text protocol is deliberately simple so
/// small local models (Qwen3, Gemma) can follow it without native tool calling.
/// </summary>
public enum WorkspaceActionKind
{
    List,
    Read,
    Write,
    Append,
    Mkdir,
    Move,
    Delete,
    Search,
    Plan,
    Done
}

public sealed record WorkspacePlanItem(string Path, string Purpose);

public sealed record WorkspaceAction(
    WorkspaceActionKind Kind,
    string? Path = null,
    string? To = null,
    string? Query = null,
    string? Content = null,
    string? Summary = null,
    IReadOnlyList<WorkspacePlanItem>? Plan = null);

public sealed record WorkspaceParseResult(WorkspaceAction? Action, string? Error, string Raw)
{
    public bool Ok => Action is not null;

    /// <summary>The reply hit the output limit inside WRITE or APPEND, so the content is only its first part.</summary>
    public bool Cut { get; init; }

    /// <summary>The reply held more than one action. Only the first is used.</summary>
    public bool HasMore { get; init; }
}

/// <summary>Parses the tagged text protocol described in the workspace system prompt.</summary>
public static partial class WorkspaceActionParser
{
    public const string EndMarker = "<<<END>>>";

    /// <param name="raw">The reply of the model.</param>
    /// <param name="complete">True when the model ended the reply itself; false when it was cut off.</param>
    public static WorkspaceParseResult Parse(string? raw, bool complete = true)
    {
        var text = (raw ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        if (string.IsNullOrWhiteSpace(text))
            return Fail("The reply was empty.", raw);

        text = DropThinking(text);
        var lines = text.Split('\n');

        // The last line of a reply that was cut off may be half a path or half a statement.
        if (!complete && !End().IsMatch(lines[^1]))
            lines = lines[..^1];

        if (FindAction(lines) is not var (start, kind, inline))
        {
            return Fail(string.IsNullOrWhiteSpace(text)
                ? "The reply only contained thinking. Reply with the action itself."
                : "No ACTION line found. The first line must be ACTION: and one of LIST, READ, WRITE, APPEND, MKDIR, MOVE, DELETE, SEARCH, PLAN or DONE.", raw);
        }

        var fields = ReadFields(lines, start + 1, out var next);
        var inlinePath = inline.Split(' ')[0];
        var path = CleanPath(fields.GetValueOrDefault("PATH") ?? inlinePath);
        var result = kind switch
        {
            WorkspaceActionKind.Write or WorkspaceActionKind.Append => ReadFile(kind, path, lines, start, ref next, complete, raw),

            WorkspaceActionKind.Move when path.Length == 0 || CleanPath(fields.GetValueOrDefault("TO")).Length == 0
                => Fail("MOVE needs PATH and TO lines.", raw),
            WorkspaceActionKind.Move => Success(new WorkspaceAction(kind, path, To: CleanPath(fields["TO"])), raw),

            WorkspaceActionKind.Read or WorkspaceActionKind.Delete or WorkspaceActionKind.Mkdir when path.Length == 0
                => Fail($"{kind.ToString().ToUpperInvariant()} needs a PATH line.", raw),
            WorkspaceActionKind.Read or WorkspaceActionKind.Delete or WorkspaceActionKind.Mkdir
                => Success(new WorkspaceAction(kind, path), raw),

            WorkspaceActionKind.List => Success(new WorkspaceAction(kind, path.Length == 0 ? "." : path), raw),
            WorkspaceActionKind.Search => ReadSearch(fields, inline, raw),
            WorkspaceActionKind.Plan => ReadPlan(lines, next, raw),
            _ => Success(new WorkspaceAction(kind, Summary: ReadSummary(lines, start + 1, inline)), raw)
        };

        // Lines after DONE are its summary, not more work.
        return result.Ok && !result.Cut && kind != WorkspaceActionKind.Done
            ? result with { HasMore = lines.Skip(next).Any(line => Action().IsMatch(Plain(line))) }
            : result;
    }

    /// <summary>
    /// Joins the next part of a long file to the part that was kept. Small models often repeat the last lines
    /// they were shown, or start the file again.
    /// </summary>
    public static string JoinParts(string kept, string next)
    {
        var head = kept.TrimEnd('\n').Split('\n');
        var tail = next.Split('\n');

        if (head.Length >= 3 && tail.Length >= 3 && head[..3].SequenceEqual(tail[..3]))
            return next;

        for (var count = Math.Min(20, Math.Min(head.Length, tail.Length)); count > 0; count--)
        {
            // A single "}" may well come twice; a line with real text does not.
            if (head[^count..].SequenceEqual(tail[..count]) && string.Concat(tail[..count]).Count(char.IsLetterOrDigit) >= 8)
                return kept + string.Join('\n', tail[count..]);
        }

        return kept + next;
    }

    /// <summary>Removes the reasoning some models print before the answer. File content may contain the same tags.</summary>
    private static string DropThinking(string text)
    {
        var opened = text.TrimStart().StartsWith("<think>", StringComparison.OrdinalIgnoreCase);
        var close = text.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (close < 0)
            return opened ? string.Empty : text;

        // Chat templates may print the opening tag themselves, so only the closing one is in the reply.
        var before = text[..close];
        return opened || !before.Split('\n').Any(line => Field().Match(Plain(line)) is { Success: true } m && IsKey(m, "CONTENT"))
            ? text[(close + "</think>".Length)..]
            : text;
    }

    private static (int Line, WorkspaceActionKind Kind, string Inline)? FindAction(string[] lines)
    {
        var bare = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = Plain(lines[i]);
            if (Action().Match(line) is { Success: true } match)
                return (i, KindOf(match), match.Groups["rest"].Value.Trim());

            if (line.Length == 0 || Fence().IsMatch(line))
                continue;
            if (bare < 0)
                bare = i;

            // Anything after this line is file content, also when it looks like an action.
            if (Field().Match(line) is { Success: true } field && IsKey(field, "CONTENT"))
                break;
        }

        // Without "ACTION:" only the first line counts, and only when it is the command alone:
        // "Read the file first" is a sentence.
        if (bare >= 0 && BareAction().Match(Plain(lines[bare])) is { Success: true } command)
            return (bare, KindOf(command), command.Groups["rest"].Value.Trim());
        return null;

        static WorkspaceActionKind KindOf(Match match) => Enum.Parse<WorkspaceActionKind>(match.Groups["name"].Value, ignoreCase: true);
    }

    /// <summary>Reads KEY: value lines up to the content, the end marker or the next action. The first value wins.</summary>
    private static Dictionary<string, string> ReadFields(string[] lines, int from, out int next)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (next = from; next < lines.Length; next++)
        {
            var line = Plain(lines[next]);
            if (End().IsMatch(line) || Fence().IsMatch(line) || Action().IsMatch(line))
                break;

            var match = Field().Match(line);
            if (!match.Success)
                continue;
            if (IsKey(match, "CONTENT") || IsKey(match, "FILES"))
                break;
            fields.TryAdd(match.Groups["key"].Value, match.Groups["value"].Value.Trim());
        }
        return fields;
    }

    private static WorkspaceParseResult ReadFile(
        WorkspaceActionKind kind, string path, string[] lines, int start, ref int next, bool complete, string? raw)
    {
        if (path.Length == 0)
            return Fail("WRITE/APPEND needs a PATH line.", raw);

        var content = new List<string>();
        var i = next;
        if (i < lines.Length && Field().Match(Plain(lines[i])) is { Success: true } header)
        {
            // Content usually starts on the next line, but may follow "CONTENT:" directly.
            if (header.Groups["value"].Value.Trim().Length > 0)
                content.Add(header.Groups["value"].Value);
            i++;
        }
        else if (i >= lines.Length || !Fence().IsMatch(lines[i].Trim()))
        {
            return Fail(complete ? "WRITE/APPEND needs a CONTENT: line, followed by the text of the file." : CutError, raw);
        }

        var ended = false;
        for (; i < lines.Length && !ended; i++)
        {
            var line = lines[i];
            ended = End().IsMatch(line);
            if (!ended && line.TrimEnd().EndsWith(EndMarker, StringComparison.Ordinal))
            {
                ended = true;
                content.Add(line.TrimEnd()[..^EndMarker.Length]);
            }
            else if (!ended)
            {
                content.Add(line);
            }
        }
        next = i;

        if (!ended && complete)
        {
            // The model stopped by itself but forgot the marker. That is fine, unless a second action got mixed in.
            for (var n = 0; n < content.Count; n++)
            {
                if (Action().IsMatch(Plain(content[n])) && content.Skip(n + 1).FirstOrDefault(l => l.Trim().Length > 0) is { } after
                    && Field().IsMatch(Plain(after)))
                {
                    return Fail($"The {EndMarker} line is missing. Send one action, and put {EndMarker} on its own line after the content.", raw);
                }
            }

            TrimEnd(content);

            // The closing fence of the whole reply is not part of the file.
            if (lines.Take(start).Any(line => Fence().IsMatch(line.Trim())) && content.Count(line => Fence().IsMatch(line.Trim())) % 2 == 1
                && content[^1].Trim() == "```")
            {
                content.RemoveAt(content.Count - 1);
                TrimEnd(content);
            }
        }

        DropFence(content, path);

        var body = content.Count == 0 ? string.Empty : string.Join('\n', content) + "\n";
        return Success(new WorkspaceAction(kind, path, Content: body), raw) with { Cut = !ended && !complete };
    }

    private static void TrimEnd(List<string> lines)
    {
        while (lines.Count > 0 && lines[^1].Trim().Length == 0)
            lines.RemoveAt(lines.Count - 1);
    }

    /// <summary>Removes a Markdown fence around the whole content. Fences inside a Markdown file stay.</summary>
    private static void DropFence(List<string> content, string path)
    {
        var first = content.FindIndex(line => line.Trim().Length > 0);
        if (first < 0 || Fence().Match(content[first].Trim()) is not { Success: true } open)
            return;

        var last = content.FindLastIndex(line => line.Trim() == open.Groups["mark"].Value);
        var closed = last > first && content.Count(line => Fence().IsMatch(line.Trim())) % 2 == 0;

        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".md" or ".mdx" or ".markdown")
        {
            // "```markdown ... ```" around everything is a wrapper; "```bash" at the top is part of the document.
            if (!closed || open.Groups["language"].Value.ToLowerInvariant() is not ("md" or "mdx" or "markdown")
                || content.Skip(last + 1).Any(line => line.Trim().Length > 0))
                return;
        }

        if (closed)
            content.RemoveRange(last, content.Count - last);
        content.RemoveRange(0, first + 1);
    }

    private static WorkspaceParseResult ReadSearch(Dictionary<string, string> fields, string inline, string? raw)
    {
        var query = (fields.GetValueOrDefault("QUERY") ?? fields.GetValueOrDefault("TEXT") ?? inline).Trim();

        // Models like to quote the text. Without the quotes it still matches everything the quoted text would.
        if (query.Length > 2 && query[0] == query[^1] && query[0] is '"' or '`' or '\'')
            query = query[1..^1];
        if (query.Length == 0)
            return Fail("SEARCH needs a QUERY line.", raw);

        var path = CleanPath(fields.GetValueOrDefault("PATH"));
        return Success(new WorkspaceAction(WorkspaceActionKind.Search, path.Length == 0 ? "." : path, Query: query), raw);
    }

    /// <summary>The whole text after SUMMARY:, because an answer to a question can have several lines.</summary>
    private static string ReadSummary(string[] lines, int from, string inline)
    {
        var text = lines.Skip(from).TakeWhile(line => !End().IsMatch(line)).ToList();
        var header = text.FindIndex(line => Field().Match(Plain(line)) is { Success: true } match && IsKey(match, "SUMMARY"));
        if (header >= 0)
        {
            text = text[header..];
            text[0] = Field().Match(Plain(text[0])).Groups["value"].Value;
        }
        else if (inline.Length > 0)
        {
            text.Insert(0, inline);
        }
        return string.Join('\n', text).Trim();
    }

    private static WorkspaceParseResult ReadPlan(string[] lines, int from, string? raw)
    {
        var items = new List<WorkspacePlanItem>();
        foreach (var line in lines.Skip(from))
        {
            if (End().IsMatch(line) || Action().IsMatch(Plain(line)))
                break;

            var bullet = Bullet().Match(line);
            if (!bullet.Success && !line.Contains('|'))
                continue;

            var body = line[bullet.Length..].Trim();
            var (path, purpose) = (body, string.Empty);
            foreach (var separator in (string[])["|", "—", " – ", " - ", ": "])
            {
                var at = body.IndexOf(separator, StringComparison.Ordinal);
                if (at <= 0)
                    continue;
                (path, purpose) = (body[..at], body[(at + separator.Length)..].Trim());
                break;
            }

            path = CleanPath(path);
            // "Create the main page" is a task, not a file.
            if (path.Length > 0 && !(path.Contains(' ') && !path.Contains('.')))
                items.Add(new WorkspacePlanItem(path, purpose));
        }

        return items.Count == 0
            ? Fail("PLAN needs a FILES section with one file per line.", raw)
            : Success(new WorkspaceAction(WorkspaceActionKind.Plan, Plan: items), raw);
    }

    private static string CleanPath(string? value)
    {
        var path = (value ?? string.Empty).Replace("**", "").Trim().Trim('`', '"', '\'').Trim().Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal))
            path = path[2..];

        // A full stop at the end of a sentence, but not "..": that must stay visible to the path check.
        return path.Length > 1 && path[^1] == '.' && path[^2] is not ('.' or '/') ? path[..^1] : path;
    }

    /// <summary>A protocol line without Markdown bold, for example "**PATH:** src/app.js".</summary>
    private static string Plain(string line)
    {
        line = line.Trim();
        return line.StartsWith("**", StringComparison.Ordinal) ? line.Replace("**", "") : line;
    }

    private static bool IsKey(Match field, string key) => field.Groups["key"].Value.Equals(key, StringComparison.OrdinalIgnoreCase);

    private const string CutError = "The reply was cut off before the content started. Send only the action.";

    private static WorkspaceParseResult Success(WorkspaceAction action, string? raw)
        => new(action, null, raw ?? string.Empty);

    private static WorkspaceParseResult Fail(string error, string? raw)
        => new(null, error, raw ?? string.Empty);

    private const string Names = "(?<name>LIST|READ|WRITE|APPEND|MKDIR|MOVE|DELETE|SEARCH|PLAN|DONE)";
    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"^[\s>#`-]*ACTION\s*[:=]\s*`?" + Names + @"\b`?\s*:?\s*(?<rest>.*)$", Loose)]
    private static partial Regex Action();

    [GeneratedRegex(@"^[>#`]*\s*(?:" + Names + @"`?\s*:?\s*(?<rest>\S*)|(?<name>DONE)\b[\s:.!-]*(?<rest>.*))$", Loose)]
    private static partial Regex BareAction();

    [GeneratedRegex(@"^[\s>#`-]*(?<key>PATH|TO|QUERY|TEXT|SUMMARY|CONTENT|FILES)\s*`?:\s?(?<value>.*)$", Loose)]
    private static partial Regex Field();

    [GeneratedRegex(@"^\s*`{0,3}\s*<{2,4}\s*/?\s*END\s*>{2,4}\s*`{0,3}\s*$", Loose)]
    private static partial Regex End();

    [GeneratedRegex(@"^(?<mark>`{3,}|~{3,})\s*(?<language>[\w+#.-]*)$")]
    private static partial Regex Fence();

    [GeneratedRegex(@"^\s*(?:[-*•+]\s*|\d+[.)]\s+)(?:\[[ xX]\]\s*)?")]
    private static partial Regex Bullet();
}
