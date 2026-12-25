using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Chat;

public class ChatPromptBuilderTests
{
    private const string Bangla = "আমাদের অফিস সকাল নয়টায় খোলে এবং বিকেল পাঁচটায় বন্ধ হয়।";

    private static AppSettings Settings(int context = 2048, int maxTokens = 512, string language = AppSettings.EnglishFirst) =>
        AppSettings.Default with { ContextSize = context, MaxTokens = maxTokens, ResponseLanguage = language };

    private static ChatPrompt Build(AppSettings settings, IReadOnlyList<ChatTurn> history, string message, params string[] passages) =>
        ChatPromptBuilder.Build(settings, "You are Rudra AI.", passages, history, message);

    private static string Words(string word, int count) => string.Join(' ', Enumerable.Repeat(word, count));

    private static List<ChatTurn> Conversation(int exchanges, int wordsPerTurn) =>
        Enumerable.Range(0, exchanges)
            .SelectMany(i => new[]
            {
                new ChatTurn("user", $"q{i} " + Words("ask", wordsPerTurn)),
                new ChatTurn("assistant", $"a{i} " + Words("say", wordsPerTurn))
            })
            .ToList();

    private static int Estimate(ChatPrompt prompt) => prompt.Turns.Sum(t => ChatPromptBuilder.EstimateTokens(t.Content));

    [Fact]
    public void A_long_history_is_cut_to_the_context_oldest_first()
    {
        var history = Conversation(exchanges: 30, wordsPerTurn: 50);

        var prompt = Build(Settings(), history, "newest question");

        Assert.True(prompt.Trimmed);
        Assert.True(Estimate(prompt) + prompt.MaxTokens < 2048);
        Assert.Equal("system", prompt.Turns[0].Role);
        Assert.Equal("user", prompt.Turns[1].Role);
        Assert.Equal(new ChatTurn("user", "newest question"), prompt.Turns[^1]);
        Assert.StartsWith("a29 ", prompt.Turns[^2].Content);
        Assert.DoesNotContain(prompt.Turns, t => t.Content.StartsWith("q0 "));
        Assert.True(prompt.Turns.Count > 6, "recent turns that fit must stay");
    }

    [Fact]
    public void A_short_history_is_sent_whole()
    {
        var history = Conversation(exchanges: 15, wordsPerTurn: 5);

        var prompt = Build(Settings(), history, "newest question");

        Assert.False(prompt.Trimmed);
        Assert.Equal(512, prompt.MaxTokens);
        Assert.Equal(history, prompt.Turns.Skip(1).SkipLast(1));
    }

    [Fact]
    public void Roles_alternate_and_turns_without_an_answer_are_left_out()
    {
        ChatTurn[] history =
        [
            new("assistant", "orphan"),
            new("user", "failed question"),
            new("user", "good question"),
            new("assistant", "good answer"),
            new("user", "question with an empty answer"),
            new("assistant", "  "),
            new("user", "another failed question")
        ];

        var prompt = Build(Settings(), history, "newest question");

        Assert.Equal(["good question", "good answer", "newest question"], prompt.Turns.Skip(1).Select(t => t.Content));
        Assert.False(prompt.Trimmed);
    }

    [Fact]
    public void A_message_that_cannot_fit_gives_a_plain_explanation()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Build(Settings(), [], Words("word", 3000)));

        Assert.StartsWith("Your message is too long", error.Message);
        Assert.Contains("2048", error.Message);
    }

    [Fact]
    public void A_system_prompt_that_cannot_fit_is_named_as_the_cause()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => ChatPromptBuilder.Build(Settings(), Words("rule", 3000), [], [], "hello"));

        Assert.StartsWith("The system prompt is too long", error.Message);
    }

    [Fact]
    public void Max_tokens_shrink_instead_of_refusing_a_long_message()
    {
        var prompt = Build(Settings(maxTokens: 1024), [], Words("word", 1300));

        Assert.InRange(prompt.MaxTokens, 256, 700);
        Assert.True(Estimate(prompt) + prompt.MaxTokens < 2048);
    }

    [Fact]
    public void Max_tokens_as_large_as_the_context_do_not_push_out_the_conversation()
    {
        var prompt = Build(Settings(maxTokens: 4096), Conversation(3, 20), "newest question");

        Assert.Equal(8, prompt.Turns.Count);
        Assert.True(Estimate(prompt) + prompt.MaxTokens < 2048);
    }

    [Fact]
    public void The_last_answer_stays_when_it_was_long()
    {
        ChatTurn[] history = [new("user", "Write an essay."), new("assistant", Words("word", 1000))];

        var prompt = Build(Settings(maxTokens: 1024), history, "Make it shorter.");

        Assert.False(prompt.Trimmed);
        Assert.Equal(4, prompt.Turns.Count);
        Assert.True(prompt.MaxTokens >= 512);
    }

    [Fact]
    public void Knowledge_gets_only_a_share_and_the_language_rule_stays_last()
    {
        var passage = "[Handbook] " + Words("fact", 200);

        var prompt = Build(Settings(maxTokens: 1024), Conversation(1, 20), "question", passage, passage, passage);

        var system = prompt.Turns[0].Content;
        Assert.Contains("[Handbook] fact", system);
        Assert.InRange(ChatPromptBuilder.EstimateTokens(system), 200, 600);
        Assert.EndsWith("Answer in clear English unless the user asks for another language.", system);
        Assert.Equal(4, prompt.Turns.Count);
    }

    [Fact]
    public void A_passage_that_is_too_long_is_shortened_at_a_word()
    {
        var prompt = Build(Settings(context: 1024, maxTokens: 512), [], "question", "[Handbook] " + Words("fact", 900));

        var system = prompt.Turns[0].Content;
        Assert.Contains("[Handbook] fact fact", system);
        Assert.DoesNotMatch(@"\bf(a|ac)?\b", system);
    }

    [Theory]
    [InlineData("en", "Answer in clear English unless the user asks for another language.")]
    [InlineData("auto", "Answer in the language of the user's latest message.")]
    public void The_response_language_is_one_short_sentence(string language, string expected)
    {
        var prompt = Build(Settings(language: language), [], "hello");

        Assert.Equal("You are Rudra AI.\n\n" + expected, prompt.Turns[0].Content);
    }

    [Fact]
    public void Token_estimates_follow_the_script()
    {
        const string english = "The office opens at nine in the morning and closes at five in the afternoon.";

        // 16 real tokens. Close to the truth, never below it.
        Assert.InRange(ChatPromptBuilder.EstimateTokens(english), 16, 24);

        // About 1.2 to 1.5 real tokens per character, where characters / 4 would say 0.25.
        Assert.True(ChatPromptBuilder.EstimateTokens(Bangla) >= Bangla.Length);
        Assert.True(ChatPromptBuilder.EstimateTokens("المكتب يفتح في التاسعة") >= 18);
        Assert.True(ChatPromptBuilder.EstimateTokens("办公室早上九点开门") >= 9);
        Assert.True(ChatPromptBuilder.EstimateTokens("1234567890") >= 10);
        Assert.True(ChatPromptBuilder.EstimateTokens(new string('a', 400)) >= 200);
        Assert.Equal(0, ChatPromptBuilder.EstimateTokens(""));
    }

    [Fact]
    public void A_long_bangla_message_is_refused_before_llama_cpp_refuses_it()
    {
        var message = string.Concat(Enumerable.Repeat(Bangla + " ", 40));
        Assert.True(message.Length / 4 < 700);

        Assert.Throws<InvalidOperationException>(() => Build(Settings(), [], message));
    }

    [Fact]
    public void Cutting_never_splits_a_surrogate_pair()
    {
        Assert.Equal("ab", ChatPromptBuilder.Cut("ab😀", 3));
        Assert.Equal("ab😀", ChatPromptBuilder.Cut("ab😀c", 4));
        Assert.Equal("", ChatPromptBuilder.Cut("😀", 1));
    }

    [Fact]
    public void Names_fit_the_column_and_blank_names_become_empty()
    {
        Assert.Equal(200, ChatPromptBuilder.CleanName(new string('x', 500), 200).Length);
        Assert.Equal("a b", ChatPromptBuilder.CleanName("  a\0 b ", 200));
        Assert.Equal("", ChatPromptBuilder.CleanName(" \0 ", 200));
        Assert.Equal("", ChatPromptBuilder.CleanName(null, 200));
    }

    [Fact]
    public void Chat_titles_end_between_two_words()
    {
        Assert.Equal("Hello there", ChatPromptBuilder.TitleFor(" Hello\n\nthere "));
        Assert.Equal("Write a Python function that reverses a string, then list…",
            ChatPromptBuilder.TitleFor("Write a Python function that reverses a string, then list two tips as bullet points."));
        Assert.Equal(60, ChatPromptBuilder.TitleFor(new string('x', 500)).Length);
    }

    [Fact]
    public void Errors_from_llama_cpp_are_shown_without_json()
    {
        var overflow = new LlamaException(400, FakeLlama.OverflowBody);
        var other = new LlamaException(500, """{"error":{"code":500,"message":"Compute error.","type":"server_error"}}""");

        Assert.True(ChatPromptBuilder.IsContextOverflow(overflow));
        Assert.False(ChatPromptBuilder.IsContextOverflow(other));
        Assert.StartsWith("This conversation is too long", ChatPromptBuilder.PlainError(overflow));
        Assert.Equal("The model server reported an error: Compute error.", ChatPromptBuilder.PlainError(other));
        Assert.DoesNotContain("{", ChatPromptBuilder.PlainError(new LlamaException(500, "{\"error\":{\"mess")));
    }
}
