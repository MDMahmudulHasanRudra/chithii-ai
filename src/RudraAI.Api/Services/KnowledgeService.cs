using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;

namespace RudraAI.Api.Services;

/// <summary>
/// Document storage plus keyword retrieval. Real vector RAG needs an embedding
/// model; until one is provisioned this ranks chunks with BM25 over whole words.
/// </summary>
public sealed class KnowledgeService(RudraDbContext db)
{
    private const int ChunkSize = 800;
    private const int ChunkOverlap = 120;

    // Limits of the columns in RudraDbContext.
    private const int MaxTitleLength = 200;
    private const int MaxFileNameLength = 260;

    public async Task<KnowledgeDocument> AddAsync(string title, string fileName, string content, CancellationToken ct)
    {
        var chunks = Chunk(content);
        var cleanFileName = ChatPromptBuilder.CleanName(fileName, MaxFileNameLength);
        var cleanTitle = ChatPromptBuilder.CleanName(title, MaxTitleLength);
        var document = new KnowledgeDocument
        {
            Title = cleanTitle.Length > 0 ? cleanTitle : ChatPromptBuilder.Cut(cleanFileName, MaxTitleLength),
            FileName = cleanFileName,
            SizeBytes = System.Text.Encoding.UTF8.GetByteCount(content),
            ChunkCount = chunks.Count
        };

        for (var i = 0; i < chunks.Count; i++)
            document.Chunks.Add(new KnowledgeChunk { Ordinal = i, Content = chunks[i] });

        db.KnowledgeDocuments.Add(document);
        await db.SaveChangesAsync(ct);
        return document;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct)
    {
        var document = await db.KnowledgeDocuments.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (document is null)
            return false;

        db.KnowledgeDocuments.Remove(document);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>The chunks that answer the question best, best first, each with its source title. Often empty.</summary>
    public async Task<IReadOnlyList<string>> RetrieveAsync(string query, CancellationToken ct, int top = 3)
    {
        var ranker = new ChunkRanker(query);
        if (!ranker.HasTerms)
            return [];

        // Read as a stream: only the scores stay in memory, not every document.
        var all = db.KnowledgeChunks.AsNoTracking()
            .Select(c => new { c.Id, c.Ordinal, c.Document!.Title, c.Content })
            .AsAsyncEnumerable();

        await foreach (var chunk in all.WithCancellation(ct))
            ranker.Add(chunk.Id, chunk.Ordinal, chunk.Title, chunk.Content);

        var best = ranker.Best(top);
        if (best.Count == 0)
            return [];

        var passages = await db.KnowledgeChunks.AsNoTracking()
            .Where(c => best.Contains(c.Id))
            .Select(c => new { c.Id, c.Document!.Title, c.Content })
            .ToDictionaryAsync(c => c.Id, c => $"[{c.Title}] {c.Content}", ct);

        return best.Where(passages.ContainsKey).Select(id => passages[id]).ToList();
    }

    /// <summary>
    /// Splits text into pieces of up to <see cref="ChunkSize"/> characters at a paragraph, sentence or
    /// word end. Each piece repeats the end of the one before, so a fact on the border is not lost.
    /// </summary>
    internal static List<string> Chunk(string content)
    {
        var text = content.Replace("\r\n", "\n");
        var chunks = new List<string>();
        var start = 0;

        while (true)
        {
            var end = text.Length - start <= ChunkSize ? text.Length : FindBreak(text, start);
            var chunk = text[start..end].Trim();
            if (chunk.Length > 0)
                chunks.Add(chunk);

            if (end == text.Length)
                return chunks;

            start = FindOverlapStart(text, end);
        }
    }

    private static int FindBreak(string text, int start)
    {
        var limit = start + ChunkSize;
        var floor = start + ChunkSize / 2;

        for (var i = limit; i > floor; i--)
            if (text[i - 1] == '\n' && text[i - 2] == '\n')
                return i;

        for (var i = limit; i > floor; i--)
            if (IsSentenceEnd(text, i))
                return i;

        for (var i = limit; i > floor; i--)
            if (char.IsWhiteSpace(text[i]))
                return i;

        for (var i = limit; i > floor; i--)
            if (!IsInsideCharacter(text, i))
                return i;

        return limit;
    }

    private static int FindOverlapStart(string text, int end)
    {
        var first = end - ChunkOverlap;

        for (var i = first; i < end; i++)
            if (IsSentenceEnd(text, i))
                return i;

        for (var i = first; i < end; i++)
            if (char.IsWhiteSpace(text[i]))
                return i;

        for (var i = first; i < end; i++)
            if (!IsInsideCharacter(text, i))
                return i;

        return end;
    }

    /// <summary>True when a sentence or a line ends just before <paramref name="index"/>.</summary>
    private static bool IsSentenceEnd(string text, int index) => text[index - 1] switch
    {
        '\n' or '\u3002' or '\uFF01' or '\uFF1F' => true,                                // Chinese and Japanese use no space
        '.' or '!' or '?' or '\u0964' or '\u0965' or '\u061F' => char.IsWhiteSpace(text[index]), // danda, Arabic question mark
        _ => false
    };

    /// <summary>True when a cut here would split a surrogate pair or take a vowel sign off its letter.</summary>
    private static bool IsInsideCharacter(string text, int index) =>
        char.IsLowSurrogate(text[index]) || IsMark(text[index]) || text[index] == '\u200D' || text[index - 1] == '\u200D';

    private static bool IsMark(char c) => char.GetUnicodeCategory(c)
        is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    /// <summary>
    /// Calls <paramref name="visit"/> with each lower-case word. Vowel signs (Bangla, Hindi, Arabic) are part of
    /// the word. Chinese, Japanese, Korean and Thai words are not separated, so those give overlapping pairs of
    /// characters. A chunk also gives the single ones, to match a question of one character.
    /// </summary>
    internal static void ForEachWord(string text, bool isQuery, Action<Span<char>> visit)
    {
        // Bangla letters such as U+09DF can also be written as two characters.
        text = text.Normalize();

        Span<char> buffer = stackalloc char[64];
        var length = 0;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (IsSpaceless(c))
            {
                Flush(buffer, ref length, visit);

                var end = i + 1;
                while (end < text.Length && IsSpaceless(text[end]))
                    end++;

                for (var k = i; k < end; k++)
                {
                    buffer[0] = text[k];
                    if (!isQuery || end - i == 1)
                        visit(buffer[..1]);

                    if (k + 1 < end)
                    {
                        buffer[1] = text[k + 1];
                        visit(buffer[..2]);
                    }
                }

                i = end - 1;
            }
            else if (IsWordCharacter(c))
            {
                if (length < buffer.Length)
                    buffer[length++] = char.ToLowerInvariant(c);
            }
            else if (c is not ('\u200C' or '\u200D' or '\u00AD')) // joiners and soft hyphens are invisible inside a word
            {
                Flush(buffer, ref length, visit);
            }
        }

        Flush(buffer, ref length, visit);
    }

    private static void Flush(Span<char> buffer, ref int length, Action<Span<char>> visit)
    {
        // A single Latin letter or digit matches almost everything.
        if (length > 1 || (length == 1 && buffer[0] >= 128))
            visit(buffer[..length]);

        length = 0;
    }

    private static bool IsWordCharacter(char c)
    {
        if (c < 128)
            return char.IsAsciiLetterOrDigit(c);

        return char.IsLetterOrDigit(c) || IsMark(c);
    }

    private static bool IsSpaceless(char c) => c
        is (>= '\u0E01' and <= '\u0EFF')     // Thai, Lao
        or (>= '\u1000' and <= '\u109F')     // Burmese
        or (>= '\u1780' and <= '\u17D3')     // Khmer
        or (>= '\u3041' and <= '\u30FF')     // Japanese kana
        or (>= '\u3400' and <= '\u4DBF')     // Chinese characters
        or (>= '\u4E00' and <= '\u9FFF')
        or (>= '\uAC00' and <= '\uD7A3');    // Korean

    /// <summary>
    /// Makes singular and plural equal: policy/policies, box/boxes, cache/caches. Changes the word in
    /// place and returns its new length. The result is a key for matching, not always a real word.
    /// </summary>
    internal static int Singular(Span<char> word)
    {
        var length = word.Length;
        if (length < 3)
            return length;

        if (length > 3 && word[length - 1] == 's' && word[length - 2] is not ('s' or 'u'))
            length--;

        if (word[length - 1] == 'y')
            word[length - 1] = 'i';
        else if (word[length - 1] == 'e' && (word[length - 2] is 'i' or 's' or 'x' or 'z'
                     || (word[length - 2] == 'h' && word[length - 3] is 'c' or 's')))
            length--;

        return length;
    }

    /// <summary>Words that say nothing about the subject of an English question.</summary>
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "about", "above", "after", "again", "all", "also", "am", "an", "and", "any", "are", "aren", "as", "at",
        "be", "because", "been", "before", "being", "below", "between", "both", "but", "by",
        "can", "cannot", "could", "couldn", "did", "didn", "do", "does", "doesn", "doing", "don", "down", "during",
        "each", "else", "etc", "ever", "every", "few", "for", "from", "further",
        "get", "gets", "give", "go", "going", "got", "had", "hadn", "has", "hasn", "have", "haven", "having", "he",
        "hello", "help", "her", "here", "hers", "herself", "hey", "hi", "him", "himself", "his", "how",
        "if", "in", "into", "is", "isn", "it", "its", "itself", "just", "know",
        "let", "like", "list", "ll", "made", "make", "many", "may", "me", "might", "more", "most", "much", "must", "my", "myself",
        "need", "no", "nor", "not", "now", "of", "off", "ok", "okay", "on", "once", "one", "only", "or", "other",
        "our", "ours", "ourselves", "out", "over", "own", "please", "re",
        "said", "same", "say", "shall", "she", "should", "shouldn", "show", "so", "some", "such",
        "tell", "than", "thank", "thanks", "that", "the", "their", "theirs", "them", "themselves", "then", "there",
        "these", "they", "thing", "things", "this", "those", "through", "to", "too", "under", "until", "up", "us", "use",
        "used", "using", "ve", "very", "want", "was", "wasn", "way", "we", "were", "weren", "what", "when", "where",
        "whether", "which", "while", "who", "whom", "whose", "why", "will", "with", "without", "won", "would",
        "wouldn", "write", "yes", "yet", "you", "your", "yours", "yourself", "yourselves",
        "describe", "explain"
    };

    /// <summary>BM25 in one pass over the chunks. Keeps only counts, so the texts can be streamed.</summary>
    internal sealed class ChunkRanker
    {
        private const double K1 = 1.2;
        private const double B = 0.75;
        private const int MaxTerms = 64;

        /// <summary>Share of the question a chunk must cover. One word of three is enough, one of four is not.</summary>
        private const double MinCoverage = 0.25;

        /// <summary>A long message is judged by this many of its rarest words.</summary>
        private const int CoverageTerms = 12;

        /// <summary>A chunk far behind the best one distracts a small model more than it helps.</summary>
        private const double MinShareOfBest = 0.4;

        private readonly Dictionary<string, int> _terms = new(StringComparer.Ordinal);
        private readonly int[] _documentFrequency;
        private readonly int[] _counts;
        private readonly List<Match> _matches = [];
        private readonly Action<Span<char>> _countWord;
        private int _length;
        private int _chunks;
        private long _totalLength;

        private sealed record Match(Guid Id, int Ordinal, int Length, (int Term, int Count)[] Hits);

        public ChunkRanker(string query)
        {
            ForEachWord(query, isQuery: true, word =>
            {
                if (_terms.Count < MaxTerms && !StopWords.Contains(word.ToString()))
                    _terms.TryAdd(word[..Singular(word)].ToString(), _terms.Count);
            });

            _documentFrequency = new int[_terms.Count];
            _counts = new int[_terms.Count];

            var lookup = _terms.GetAlternateLookup<ReadOnlySpan<char>>();
            _countWord = word =>
            {
                _length++;
                if (lookup.TryGetValue(word[..Singular(word)], out var term))
                    _counts[term]++;
            };
        }

        public bool HasTerms => _terms.Count > 0;

        public void Add(Guid id, int ordinal, string title, string content)
        {
            _length = 0;
            Array.Clear(_counts);
            ForEachWord(title, isQuery: false, _countWord);
            ForEachWord(content, isQuery: false, _countWord);

            _chunks++;
            _totalLength += _length;

            var hits = new List<(int Term, int Count)>();
            for (var term = 0; term < _counts.Length; term++)
            {
                if (_counts[term] == 0)
                    continue;

                hits.Add((term, _counts[term]));
                _documentFrequency[term]++;
            }

            if (hits.Count > 0)
                _matches.Add(new Match(id, ordinal, _length, [.. hits]));
        }

        public IReadOnlyList<Guid> Best(int top)
        {
            if (_matches.Count == 0)
                return [];

            // A word that is in no chunk counts as a rare one: the question asks for something that is not here.
            var weights = _documentFrequency
                .Select(df => Math.Log(1 + (_chunks - Math.Max(df, 1) + 0.5) / (Math.Max(df, 1) + 0.5)))
                .ToArray();

            // "1 +" because in a small collection the weight of every word is close to zero.
            var needed = MinCoverage * weights.Select(w => 1 + w).OrderDescending().Take(CoverageTerms).Sum();
            var averageLength = (double)_totalLength / _chunks;

            var ranked = _matches
                .Where(m => m.Hits.Sum(h => 1 + weights[h.Term]) > needed)
                .Select(m => (Match: m, Score: m.Hits.Sum(h =>
                    weights[h.Term] * h.Count * (K1 + 1) / (h.Count + K1 * (1 - B + B * m.Length / averageLength)))))
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Match.Ordinal)
                .ThenBy(x => x.Match.Id)
                .Take(top)
                .ToList();

            return ranked
                .Where(x => x.Score >= ranked[0].Score * MinShareOfBest)
                .Select(x => x.Match.Id)
                .ToList();
        }
    }
}
