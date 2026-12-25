using System.Text;
using System.Text.Json;

namespace RudraAI.Api.Services;

/// <summary>What goes to the model. <see cref="Trimmed"/> means older messages were left out.</summary>
public sealed record ChatPrompt(IReadOnlyList<ChatTurn> Turns, int MaxTokens, bool Trimmed);

/// <summary>
/// Fits a console chat into the model's context: the system prompt and the newest message always,
/// then knowledge, then as much recent history as there is room for. llama.cpp rejects a request
/// that is one token too long, so everything here is estimated on the high side.
/// </summary>
internal static class ChatPromptBuilder
{
    /// <summary>Role markers and separators that a chat template adds around each message.</summary>
    private const int TokensPerTurn = 8;

    /// <summary>A shorter piece of reference text than this says nothing useful.</summary>
    private const int MinPassageTokens = 48;

    private const string KnowledgeHeader = "Use the following reference material when it is relevant:\n";
    private const string KnowledgeSeparator = "\n\n---\n\n";

    /// <summary>No context can hold more turns than this, so there is no point in reading more.</summary>
    public static int MostTurnsThatFit(int contextSize) => Math.Max(1, contextSize / TokensPerTurn);

    /// <param name="passages">Reference texts, best first.</param>
    /// <param name="history">Earlier user and assistant turns, oldest first.</param>
    /// <exception cref="InvalidOperationException">The new message alone does not fit. The text is for the user.</exception>
    public static ChatPrompt Build(
        AppSettings settings,
        string systemPrompt,
        IReadOnlyList<string> passages,
        IReadOnlyList<ChatTurn> history,
        string message)
    {
        var context = settings.ContextSize;
        var usable = context - Math.Clamp(context / 20, 32, 512);
        var system = JoinBlocks(systemPrompt, LanguageInstruction(settings.ResponseLanguage));
        var newest = new ChatTurn("user", message);

        // Tokens left for knowledge, history and the answer.
        var room = usable - Cost("system", system) - Cost(newest);
        var shortestAnswer = Math.Min(settings.MaxTokens, Math.Clamp(context / 8, 32, 256));
        if (room < shortestAnswer)
        {
            var tooLong = Cost("system", system) > Cost(newest) ? "The system prompt" : "Your message";
            throw new InvalidOperationException(
                $"{tooLong} is too long for the current context size ({context} tokens). " +
                "Shorten it, or raise the context size in Settings and load the model again.");
        }

        // A large "max tokens" must not push out the whole conversation, so the answer
        // reserves at most half of the context. It still gets whatever stays free.
        var answer = Math.Min(settings.MaxTokens, context / 2);

        var knowledge = JoinPassages(passages, Math.Min((usable - answer) / 2, room - answer));
        if (knowledge is not null)
        {
            // The language rule stays last: reference text may be in another language.
            system = JoinBlocks(systemPrompt, knowledge, LanguageInstruction(settings.ResponseLanguage));
            room = usable - Cost("system", system) - Cost(newest);
        }

        var exchanges = Exchanges(history);
        var kept = exchanges.Count;
        while (kept > 0)
        {
            var (question, reply) = exchanges[kept - 1];
            var cost = Cost(question) + Cost(reply);

            // "Shorter, please" is useless without the last answer, so the last exchange
            // may take part of the space that is reserved for the new one.
            var reserved = kept == exchanges.Count ? Math.Min(settings.MaxTokens, context / 4) : answer;
            if (room - cost < reserved)
                break;

            room -= cost;
            kept--;
        }

        var turns = new List<ChatTurn> { new("system", system) };
        foreach (var (question, reply) in exchanges.Skip(kept))
        {
            turns.Add(question);
            turns.Add(reply);
        }

        turns.Add(newest);
        return new ChatPrompt(turns, Math.Min(settings.MaxTokens, room), Trimmed: kept > 0);
    }

    /// <summary>One short sentence: a small model follows that best.</summary>
    private static string LanguageInstruction(string responseLanguage) =>
        responseLanguage == AppSettings.MatchUser
            ? "Answer in the language of the user's latest message."
            : "Answer in clear English unless the user asks for another language.";

    /// <summary>
    /// Pairs each question with its answer. Some chat templates (Gemma 3) accept only strictly
    /// alternating roles, and a question that never got an answer would confuse the model.
    /// </summary>
    private static List<(ChatTurn Question, ChatTurn Reply)> Exchanges(IReadOnlyList<ChatTurn> history)
    {
        var exchanges = new List<(ChatTurn Question, ChatTurn Reply)>();
        ChatTurn? question = null;

        foreach (var turn in history)
        {
            if (string.IsNullOrWhiteSpace(turn.Content))
                continue;

            if (turn.Role == "user")
            {
                question = turn;
            }
            else if (question is not null)
            {
                exchanges.Add((question, turn));
                question = null;
            }
            else if (exchanges.Count > 0)
            {
                var (earlier, reply) = exchanges[^1];
                exchanges[^1] = (earlier, reply with { Content = reply.Content + "\n\n" + turn.Content });
            }
        }

        return exchanges;
    }

    private static string? JoinPassages(IReadOnlyList<string> passages, int budget)
    {
        var text = new StringBuilder();
        var left = budget - EstimateTokens(KnowledgeHeader);

        foreach (var passage in passages)
        {
            if (left < MinPassageTokens)
                break;

            var fits = EstimateTokens(passage) <= left;
            if (!fits && text.Length > 0)
                continue;

            var part = fits ? passage : CutToTokens(passage, left);
            text.Append(text.Length == 0 ? KnowledgeHeader : KnowledgeSeparator).Append(part);
            left -= EstimateTokens(part) + EstimateTokens(KnowledgeSeparator);
        }

        return text.Length == 0 ? null : text.ToString();
    }

    private static string JoinBlocks(params string?[] blocks) =>
        string.Join("\n\n", blocks.Where(b => !string.IsNullOrWhiteSpace(b)).Select(b => b!.Trim()));

    private static int Cost(ChatTurn turn) => Cost(turn.Role, turn.Content);

    private static int Cost(string role, string content) => TokensPerTurn + EstimateTokens(content);

    /// <summary>
    /// Token count without the tokenizer, on the high side. English is close to one token per word,
    /// but scripts that a small vocabulary covers badly cost one token or more per character.
    /// </summary>
    public static int EstimateTokens(ReadOnlySpan<char> text)
    {
        var tokens = 0.0;
        var i = 0;

        while (i < text.Length)
        {
            var start = i;
            var c = text[i++];

            if (IsLatinLetter(c))
            {
                var ascii = c < 128;
                while (i < text.Length && IsLatinLetter(text[i])
                       && !(char.IsAsciiLetterUpper(text[i]) && char.IsAsciiLetterLower(text[i - 1])))
                {
                    ascii &= text[i++] < 128;
                }

                // Accented words and long runs (hashes, base64) split into many small pieces.
                var length = i - start;
                tokens += ascii && length <= 20 ? (length + 4) / 5 : (length + 1) / 2;
            }
            else if (char.IsWhiteSpace(c))
            {
                while (i < text.Length && char.IsWhiteSpace(text[i]))
                    i++;

                // One space belongs to the word after it.
                if (c != ' ' || i - start > 1)
                    tokens += 1 + (i - start) / 16;
            }
            else if (c < 128)
            {
                // Digits are one token each; a ruler such as "-----" is shorter than it looks.
                while (!char.IsAsciiDigit(c) && i < text.Length && text[i] == c)
                    i++;
                tokens += 1 + (i - start - 1) / 4;
            }
            else
            {
                tokens += TokensPerCharacter(c);
            }
        }

        return (int)Math.Ceiling(tokens);
    }

    private static bool IsLatinLetter(char c) =>
        char.IsAsciiLetter(c) || c is >= '\u00C0' and <= '\u024F' or >= '\u1E00' and <= '\u1EFF';

    private static double TokensPerCharacter(char c) => c switch
    {
        >= '\u0400' and < '\u0530' => 0.75, // Cyrillic
        < '\u0900' => 1,                    // Greek, Hebrew, Arabic, signs
        < '\u0A00' => 1.5,                  // Devanagari, Bangla
        >= '\u0E00' and < '\u0E80' => 1.5,  // Thai
        < '\u2000' => 2.5,                  // other Indic scripts, Burmese, Khmer
        < '\u2E80' => 1,                    // typographic punctuation, symbols
        < '\uD800' => 1.25,                 // Chinese, Japanese, Korean
        _ => 1.5                            // emoji are two of these
    };

    private static string CutToTokens(string text, int budget)
    {
        var low = 0;
        var high = text.Length;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (EstimateTokens(text.AsSpan(0, middle)) <= budget)
                low = middle;
            else
                high = middle - 1;
        }

        if (low == text.Length)
            return text;

        var space = text.AsSpan(0, low).LastIndexOfAny(' ', '\n');
        return space > low / 2 ? text[..space] : Cut(text, low);
    }

    /// <summary>Shortens text without cutting a character (surrogate pair) in half.</summary>
    public static string Cut(string text, int maxLength)
    {
        if (text.Length <= maxLength)
            return text;

        return text[..(maxLength > 0 && char.IsHighSurrogate(text[maxLength - 1]) ? maxLength - 1 : maxLength)];
    }

    /// <summary>PostgreSQL text cannot hold NUL, and names have a length limit. Empty when nothing is left.</summary>
    public static string CleanName(string? text, int maxLength) =>
        Cut((text ?? string.Empty).Replace("\0", string.Empty).Trim(), maxLength).TrimEnd();

    /// <summary>llama.cpp: "request (2261 tokens) exceeds the available context size", type exceed_context_size_error.</summary>
    public static bool IsContextOverflow(Exception exception) =>
        exception is LlamaException
        && (exception.Message.Contains("exceed_context_size", StringComparison.OrdinalIgnoreCase)
            || (exception.Message.Contains("context size", StringComparison.OrdinalIgnoreCase)
                && exception.Message.Contains("exceed", StringComparison.OrdinalIgnoreCase)));

    /// <summary>What a person should read when the model server fails. The details belong in the log.</summary>
    public static string PlainError(Exception exception) => exception switch
    {
        LlamaException when IsContextOverflow(exception) =>
            "This conversation is too long for the model's context size. Start a new chat, send a shorter message, " +
            "or raise the context size in Settings and load the model again.",
        LlamaException { StatusCode: 503 } => "The model is still loading. Try again in a moment.",
        LlamaException when ServerMessage(exception.Message) is { } detail => "The model server reported an error: " + detail,
        LlamaException => "The model server reported an error. Try again.",
        HttpRequestException or IOException => "The model server stopped responding. Check that a model is loaded, then try again.",
        OperationCanceledException or TimeoutException => "The model took too long to answer. Try again.",
        _ => "Something went wrong while answering. Try again."
    };

    /// <summary>Takes error.message out of the JSON that llama.cpp answered with.</summary>
    private static string? ServerMessage(string text)
    {
        var start = text.IndexOf('{');
        if (start < 0)
            return null;

        try
        {
            using var doc = JsonDocument.Parse(text[start..]);
            return doc.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(message.GetString())
                    ? message.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
