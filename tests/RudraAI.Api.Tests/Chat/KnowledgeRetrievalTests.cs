using RudraAI.Api.Controllers;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Chat;

public class KnowledgeRetrievalTests
{
    private static readonly string[] Handbook =
    [
        "Refunds are accepted within 30 days of the purchase.",
        "The office opens at nine. What is the dress code? There is none.",
        "To reset the router, hold the button for ten seconds.",
        "Holiday requests are sent to the manager two weeks before the holiday.",
        "Our company policies are reviewed every year in March."
    ];

    private static List<string> Search(string query, params string[] chunks)
    {
        var ranker = new KnowledgeService.ChunkRanker(query);
        var ids = chunks.ToDictionary(_ => Guid.NewGuid(), c => c);
        var ordinal = 0;
        foreach (var (id, content) in ids)
            ranker.Add(id, ordinal++, "Notes", content);
        return ranker.Best(3).Select(id => ids[id]).ToList();
    }

    private static List<string> Words(string text, bool isQuery = false)
    {
        var words = new List<string>();
        KnowledgeService.ForEachWord(text, isQuery, w => words.Add(w.ToString()));
        return words;
    }

    [Theory]
    [InlineData("What is the capital of France?")]
    [InlineData("What is this about, and how do I use it?")]
    [InlineData("Write me a poem about the sea")]
    [InlineData("")]
    public void Unrelated_questions_get_nothing(string query) => Assert.Empty(Search(query, Handbook));

    [Theory]
    [InlineData("What is the refund window?", 0)]
    [InlineData("How do I reset my router?", 2)]
    [InlineData("Is there a company policy?", 4)]
    [InlineData("OFFICE, opening hours", 1)]
    public void The_matching_chunk_comes_first(string query, int expected) =>
        Assert.Equal(Handbook[expected], Search(query, Handbook)[0]);

    [Fact]
    public void Words_match_whole_and_not_as_part_of_another_word() =>
        Assert.Empty(Search("art", "The party will start in the department."));

    [Fact]
    public void Rare_words_count_more_than_common_ones()
    {
        string[] chunks = [.. Enumerable.Range(0, 20).Select(i => $"The printer on floor {i} is a printer."), "Toner is in the storage room."];

        Assert.Equal("Toner is in the storage room.", Search("printer toner", chunks)[0]);
    }

    [Fact]
    public void All_chunks_are_read_not_only_the_first_two_thousand()
    {
        string[] chunks = [.. Enumerable.Range(0, 5000).Select(i => $"Filler text number {i}."), "The wifi password is on the fridge."];

        Assert.Equal(["The wifi password is on the fridge."], Search("wifi password", chunks));
    }

    [Fact]
    public void Bangla_words_keep_their_vowel_signs_and_end_at_the_danda()
    {
        Assert.Equal(["অফিস", "কখন", "খোলে"], Words("অফিস কখন খোলে।"));
        Assert.Equal(
            "অফিস সকাল নয়টায় খোলে।",
            Search("অফিস কখন খোলে?", "ছুটির আবেদন আগে দিতে হবে।", "অফিস সকাল নয়টায় খোলে।")[0]);
    }

    [Fact]
    public void Both_spellings_of_a_bangla_letter_are_the_same_word() =>
        Assert.Equal(Words("সম\u09DF"), Words("সম\u09AF\u09BC"));

    [Fact]
    public void Chinese_is_matched_without_spaces()
    {
        Assert.Equal(["退款", "款期"], Words("退款期", isQuery: true));
        Assert.Equal("退款需在三十天内申请。", Search("退款", "办公室早上九点开门。", "退款需在三十天内申请。")[0]);
        Assert.Equal("喝水有益健康。", Search("水", "办公室早上九点开门。", "喝水有益健康。")[0]);
    }

    [Theory]
    [InlineData("policy", "policies")]
    [InlineData("day", "days")]
    [InlineData("box", "boxes")]
    [InlineData("cache", "caches")]
    [InlineData("match", "matches")]
    [InlineData("house", "houses")]
    [InlineData("movie", "movies")]
    [InlineData("class", "classes")]
    [InlineData("status", "statuses")]
    [InlineData("api", "apis")]
    public void Singular_and_plural_are_equal(string one, string many) => Assert.Equal(Key(one), Key(many));

    [Theory]
    [InlineData("car", "care")]
    [InlineData("plan", "plane")]
    public void Different_words_stay_different(string one, string other) => Assert.NotEqual(Key(one), Key(other));

    private static string Key(string word)
    {
        var letters = word.ToCharArray();
        return new string(letters, 0, KnowledgeService.Singular(letters));
    }

    [Fact]
    public void Chunks_end_at_sentences_and_overlap()
    {
        var sentences = Enumerable.Range(0, 60).Select(i => $"Sentence number {i} says something useful.").ToList();

        var chunks = KnowledgeService.Chunk(string.Join(' ', sentences));

        Assert.True(chunks.Count > 2);
        Assert.All(chunks, c => Assert.InRange(c.Length, 1, 800));
        Assert.All(chunks, c => Assert.StartsWith("Sentence number", c));
        Assert.All(chunks, c => Assert.EndsWith("useful.", c));
        Assert.All(sentences, s => Assert.Contains(chunks, c => c.Contains(s)));
        for (var i = 1; i < chunks.Count; i++)
            Assert.Contains(chunks[i][..40], chunks[i - 1]);
    }

    [Fact]
    public void Text_without_spaces_is_not_cut_inside_a_character()
    {
        var emoji = KnowledgeService.Chunk("x" + string.Concat(Enumerable.Repeat("😀", 1500)));
        Assert.All(emoji, c => Assert.False(char.IsLowSurrogate(c[0]) || char.IsHighSurrogate(c[^1])));

        var bangla = KnowledgeService.Chunk("ক" + string.Concat(Enumerable.Repeat("কি", 1500)));
        Assert.All(bangla, c => Assert.Equal('ক', c[0]));
    }

    [Fact]
    public void Short_text_is_one_chunk() =>
        Assert.Equal(["One.\n\nTwo."], KnowledgeService.Chunk("One.\r\n\r\nTwo.\r\n"));

    [Fact]
    public void Binary_content_is_refused()
    {
        Assert.False(KnowledgeController.IsPlainText("%PDF-1.7 \0\0"));
        Assert.True(KnowledgeController.IsPlainText("Plain text, বাংলা"));
    }

    [Fact]
    public void Message_search_treats_wildcards_as_text() =>
        Assert.Equal(@"%50\%\_a\\b%", ChatController.ContainsPattern(@"50%_a\b"));
}
