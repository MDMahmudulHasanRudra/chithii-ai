using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Workspace;

public class WorkspaceAgentLoopTests
{
    private sealed class Agent : IDisposable
    {
        public Agent(string prompt = "Change the project", bool build = false, Action<WorkspaceOptions>? configure = null)
        {
            Ws = new WorkspaceFixture(configure);
            Run = new WorkspaceRun
            {
                ProjectPath = WorkspaceFixture.Project,
                Prompt = prompt,
                Mode = build ? WorkspaceRunMode.Build : WorkspaceRunMode.Chat
            };
        }

        public WorkspaceFixture Ws { get; }
        public WorkspaceRun Run { get; }
        public FakeModel Model { get; } = new();
        public WorkspaceRunRegistry Registry { get; } = new();
        public List<WorkspaceStep> Steps { get; } = [];
        public Func<(string, int)> Loaded { get; set; } = () => ("small-model", 8_192);
        public Action<WorkspaceStep?>? OnSave { get; set; }

        public async Task RunAsync(CancellationToken apiStopping = default)
        {
            var client = new LlamaClient(new HttpClient(Model) { BaseAddress = new Uri("http://model") });
            var loop = new WorkspaceAgentLoop(
                Run, Ws.Files, new WorkspacePromptBuilder(), client, Registry, Ws.Options, NullLogger.Instance,
                _ => Task.FromResult(Loaded()), SaveAsync);
            await loop.RunAsync(Registry.Begin(Run.Id, apiStopping));
        }

        // The same limits as the database columns.
        private Task SaveAsync(WorkspaceStep? step)
        {
            if (step is not null)
            {
                Assert.InRange(step.Summary.Length, 0, 1_000);
                Assert.InRange(step.Path?.Length ?? 0, 0, 500);
                Assert.DoesNotContain('\0', step.Summary + step.Detail);
                new UTF8Encoding(false, true).GetBytes(step.Summary + step.Detail);
                Steps.Add(step);
            }
            Assert.InRange(Run.Error?.Length ?? 0, 0, 2_000);
            OnSave?.Invoke(step);
            return Task.CompletedTask;
        }

        public void Dispose() => Ws.Dispose();
    }

    private static string Write(string path, string content) => $"ACTION: WRITE\nPATH: {path}\nCONTENT:\n{content}<<<END>>>";
    private const string Done = "ACTION: DONE\nSUMMARY: Finished.";

    [Fact]
    public async Task Edits_a_file_it_has_read()
    {
        using var agent = new Agent();
        agent.Ws.Put("a.js", "const a = 1;\r\n");
        agent.Model.Says("ACTION: READ\nPATH: a.js").Says(Write("a.js", "const a = 2;\n")).Says(Done);

        await agent.RunAsync();

        Assert.Equal(WorkspaceRunStatus.Completed, agent.Run.Status);
        Assert.Equal("const a = 2;\r\n", agent.Ws.Text("a.js"));
        Assert.Equal("Finished.", agent.Steps[^1].Summary);
        Assert.Equal((300, 30), (agent.Run.PromptTokens, agent.Run.CompletionTokens));
        Assert.Equal(Enumerable.Range(0, agent.Steps.Count), agent.Steps.Select(s => s.Index));
    }

    [Fact]
    public async Task Reading_a_long_file_with_emoji_does_not_break_the_run()
    {
        using var agent = new Agent();
        agent.Ws.Put("a.txt", string.Concat(Enumerable.Repeat("😀", 900)));
        agent.Model.Says("ACTION: READ\nPATH: a.txt").Says(Done);

        await agent.RunAsync();

        Assert.Equal(WorkspaceRunStatus.Completed, agent.Run.Status);
    }

    [Fact]
    public async Task Never_replaces_a_file_the_model_cannot_see()
    {
        using var agent = new Agent();
        agent.Ws.Put("a.js", "mine();\n");
        agent.Ws.Put("b.js", "other();\n");
        agent.Model
            .Does(() => { }, Write("a.js", "blind();\n"))
            .Does(() => Assert.Equal("mine();\n", agent.Ws.Text("a.js")), "ACTION: READ\nPATH: b.js")
            .Says(Write("a.js", "still blind();\n"))
            .Does(() => Assert.Equal("mine();\n", agent.Ws.Text("a.js")), Write("a.js", "mine();\nmore();\n"))
            .Says(Done);

        await agent.RunAsync();

        Assert.Contains("mine();", agent.Model.Calls[1].User);
        Assert.Contains("mine();", agent.Model.Calls[3].User);
        Assert.Equal("mine();\nmore();\n", agent.Ws.Text("a.js"));
    }

    [Fact]
    public async Task Never_rewrites_a_file_that_does_not_fit_in_the_prompt()
    {
        using var agent = new Agent();
        var text = string.Concat(Enumerable.Range(0, 2_000).Select(i => $"line {i}\n"));
        agent.Ws.Put("big.txt", text);
        agent.Model.Says("ACTION: READ\nPATH: big.txt").Says(Write("big.txt", "line 0\n")).Says(Done);

        await agent.RunAsync();

        Assert.Equal(text, agent.Ws.Text("big.txt"));
        Assert.Contains("not seen the whole file", agent.Model.Calls[1].User);
        Assert.Contains("too long", agent.Model.Calls[2].User);
    }

    [Fact]
    public async Task Does_not_overwrite_what_the_user_typed_during_the_run()
    {
        using var agent = new Agent();
        agent.Ws.Put("a.js", "old();\n");
        agent.Model
            .Says("ACTION: READ\nPATH: a.js")
            .Does(() => agent.Ws.Put("a.js", "typed by the user();\n"), Write("a.js", "new();\n"))
            .Says(Done);

        await agent.RunAsync();

        Assert.Equal("typed by the user();\n", agent.Ws.Text("a.js"));
        Assert.Contains("typed by the user", agent.Model.Calls[2].User);
    }

    [Fact]
    public async Task A_file_longer_than_one_reply_is_saved_only_when_it_is_whole()
    {
        using var agent = new Agent();
        var nothingYet = () => Assert.Empty(agent.Ws.ProjectFiles());
        agent.Model
            .IsCutOffAfter("ACTION: WRITE\nPATH: app.js\nCONTENT:\nfunction one() {}\nfunction two() {}\nfunct")
            .Does(nothingYet, Done)
            .IsCutOffAfter("ACTION: APPEND\nPATH: app.js\nCONTENT:\nfunction two() {}\nfunction three() {}\nfu")
            .Does(nothingYet, "ACTION: APPEND\nPATH: app.js\nCONTENT:\nfunction four() {}\n<<<END>>>")
            .Says(Done);

        await agent.RunAsync();

        Assert.Equal("function one() {}\nfunction two() {}\nfunction three() {}\nfunction four() {}\n", agent.Ws.Text("app.js"));
        Assert.Equal(WorkspaceRunStatus.Completed, agent.Run.Status);
        Assert.Equal("Create", Assert.Single(agent.Ws.Log()).Kind.ToString());
        Assert.Contains("UNFINISHED FILE: app.js", agent.Model.Calls[1].User);
        Assert.Contains("function two() {}", agent.Model.Calls[1].User);
    }

    [Fact]
    public async Task A_file_that_is_never_finished_is_not_saved_and_the_run_says_so()
    {
        using var agent = new Agent();
        for (var i = 0; i < 5; i++)
            agent.Model.IsCutOffAfter($"ACTION: APPEND\nPATH: app.js\nCONTENT:\nsome line number {i}\nhal");

        await agent.RunAsync();

        Assert.Equal(WorkspaceRunStatus.Failed, agent.Run.Status);
        Assert.Contains("app.js", agent.Run.Error);
        Assert.Empty(agent.Ws.ProjectFiles());
    }

    [Fact]
    public async Task A_new_version_that_is_cut_off_leaves_the_old_file()
    {
        using var agent = new Agent();
        agent.Ws.Put("a.js", "one();\ntwo();\n");
        agent.Model.Says("ACTION: READ\nPATH: a.js").IsCutOffAfter("ACTION: WRITE\nPATH: a.js\nCONTENT:\none();\ntw").Says(Done);

        await agent.RunAsync();

        Assert.Equal("one();\ntwo();\n", agent.Ws.Text("a.js"));
        Assert.Contains("a.js was not changed", agent.Model.Calls[2].User);
    }

    [Fact]
    public async Task Builds_the_plan_that_the_user_approved()
    {
        using var agent = new Agent(build: true);
        agent.OnSave = _ =>
        {
            if (agent.Run.Status == WorkspaceRunStatus.AwaitingPlanApproval)
                Assert.True(agent.Registry.ApprovePlan(agent.Run.Id, """[{"path":"app-one/b.txt","purpose":"added by the user"}]"""));
        };
        agent.Model
            .Says("ACTION: PLAN\nFILES:\n- a.txt | first\n- dist/x.js | output\n<<<END>>>")
            .Says(Write("b.txt", "b\n"));

        await agent.RunAsync();

        Assert.Equal(WorkspaceRunStatus.Completed, agent.Run.Status);
        Assert.Equal(["b.txt"], agent.Ws.ProjectFiles());
        Assert.Contains("NEXT FILE: b.txt", agent.Model.Calls[1].User);
        Assert.Contains("b.txt", agent.Run.PlanJson);
        Assert.Contains(agent.Steps, s => s.Summary.StartsWith("Left out of the plan") && s.Summary.Contains("dist/x.js"));
    }

    [Fact]
    public async Task Stopping_while_a_plan_waits_is_a_cancel_and_not_a_timeout()
    {
        for (var i = 0; i < 20; i++)
        {
            using var agent = new Agent(build: true);
            agent.Model.Says("ACTION: PLAN\nFILES:\n- a.txt | first\n<<<END>>>");
            agent.OnSave = _ =>
            {
                if (agent.Run.Status == WorkspaceRunStatus.AwaitingPlanApproval)
                    ThreadPool.QueueUserWorkItem(_ => agent.Registry.Cancel(agent.Run.Id));
            };

            await agent.RunAsync();

            Assert.Equal((WorkspaceRunStatus.Cancelled, "Cancelled."), (agent.Run.Status, agent.Run.Error));
        }
    }

    [Fact]
    public async Task An_api_shutdown_is_not_recorded_as_cancelled_by_the_user()
    {
        using var agent = new Agent();
        using var stopping = new CancellationTokenSource();
        agent.Model.Does(stopping.Cancel, "ACTION: LIST");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => agent.RunAsync(stopping.Token));

        Assert.Equal(WorkspaceRunStatus.Running, agent.Run.Status);
    }

    [Fact]
    public async Task Stops_when_the_model_goes_back_and_forth()
    {
        using var agent = new Agent();
        agent.Ws.Put("a.js", "x\n");
        for (var i = 0; i < 4; i++)
            agent.Model.Says("ACTION: LIST\nPATH: .").Says("ACTION: READ\nPATH: a.js");

        await agent.RunAsync();

        Assert.Equal(WorkspaceRunStatus.Failed, agent.Run.Status);
        Assert.Contains("repeated the same action", agent.Run.Error);
        Assert.Equal(7, agent.Model.Calls.Count);
    }

    [Fact]
    public async Task Explains_a_protected_folder_and_gives_up_after_many_errors()
    {
        using var agent = new Agent();
        for (var i = 0; i < 6; i++)
            agent.Model.Says(Write($"dist/app{i}.js", "x\n"));

        await agent.RunAsync();

        Assert.Contains("ERROR: \"dist\" is protected", agent.Model.Calls[1].User);
        Assert.Equal(WorkspaceRunStatus.Failed, agent.Run.Status);
        Assert.Contains("\"dist\" is protected", agent.Run.Error);
        Assert.Empty(agent.Ws.ProjectFiles());
    }

    [Fact]
    public async Task The_same_append_is_not_added_twice()
    {
        using var agent = new Agent();
        const string append = "ACTION: APPEND\nPATH: log.txt\nCONTENT:\nline\n<<<END>>>";
        agent.Model.Says(append).Says(append).Says(append);

        await agent.RunAsync();

        Assert.Equal("line\n", agent.Ws.Text("log.txt"));
        Assert.Equal(WorkspaceRunStatus.Completed, agent.Run.Status);
    }

    [Fact]
    public async Task A_bad_reply_does_not_make_the_model_forget_the_file_it_read()
    {
        using var agent = new Agent();
        agent.Ws.Put("a.js", "secret_name();\n");
        agent.Model.Says("ACTION: READ\nPATH: a.js").Says("Sure, I will do that!").Says(Write("a.js", "new_name();\n")).Says(Done);

        await agent.RunAsync();

        Assert.Contains("secret_name();", agent.Model.Calls[2].User);
        Assert.Contains("could not be used", agent.Model.Calls[2].User);
        Assert.Equal("new_name();\n", agent.Ws.Text("a.js"));
    }

    [Fact]
    public async Task Tells_the_model_that_only_its_first_action_was_used()
    {
        using var agent = new Agent();
        agent.Model.Says(Write("a.txt", "a\n") + "\n" + Write("b.txt", "b\n")).Says(Write("b.txt", "b\n")).Says(Done);

        await agent.RunAsync();

        Assert.Contains("Only your first action was used", agent.Model.Calls[1].User);
        Assert.Equal(["a.txt", "b.txt"], agent.Ws.ProjectFiles());
    }

    [Fact]
    public async Task Carries_on_when_the_model_is_switched_during_a_run()
    {
        using var agent = new Agent();
        agent.Model
            .Says("ACTION: LIST")
            .Throws(() =>
            {
                agent.Loaded = () => ("other-model", 8_192);
                return new HttpRequestException("connection closed");
            })
            .Says(Done);

        await agent.RunAsync();

        Assert.Equal((WorkspaceRunStatus.Completed, "other-model"), (agent.Run.Status, agent.Run.ModelSlug));
        Assert.Contains(agent.Steps, s => s.Summary.Contains("changed to other-model"));
    }

    [Fact]
    public async Task Success_claimed_without_doing_anything_is_not_believed()
    {
        using var agent = new Agent();
        agent.Ws.Put("a.js", "const a = 1;\n");
        agent.Model.Says("ACTION: DONE\nSUMMARY: I changed a.js.").Says("ACTION: READ\nPATH: a.js").Says(Write("a.js", "const a = 2;\n")).Says(Done);

        await agent.RunAsync();

        Assert.Equal("const a = 2;\n", agent.Ws.Text("a.js"));
        Assert.DoesNotContain(agent.Steps, s => s.Summary.Contains("I changed a.js") || s.Summary.Contains("No files were changed"));
    }

    [Fact]
    public async Task A_run_without_changes_says_so()
    {
        using var agent = new Agent();
        agent.Model.Says(Done).Says("ACTION: DONE\nSUMMARY: I changed a.js.");

        await agent.RunAsync();

        Assert.Equal(WorkspaceRunStatus.Completed, agent.Run.Status);
        Assert.Equal("No files were changed in this run.", agent.Steps[^1].Summary);
    }

    [Fact]
    public async Task Carries_on_when_the_model_stops_in_the_middle_of_a_reply()
    {
        using var agent = new Agent();
        agent.Model.Says("ACTION: LIST").BreaksOffAfter("ACTION: WRI").Says(Done);

        await agent.RunAsync();

        Assert.Equal(WorkspaceRunStatus.Completed, agent.Run.Status);
        Assert.Contains(agent.Steps, s => s.Summary.Contains("connection to the model was lost"));
    }

    [Fact]
    public async Task A_file_full_of_numbers_still_fits_in_the_prompt()
    {
        using var agent = new Agent();
        agent.Ws.Put("data.csv", string.Concat(Enumerable.Repeat("3.14159,2.71828,1.41421\n", 500)));
        agent.Model.Says("ACTION: READ\nPATH: data.csv").Says(Done);

        await agent.RunAsync();

        // Nearly every character of such a file is a token of its own.
        Assert.InRange(agent.Model.Calls[^1].User.Count(char.IsAsciiDigit), 1_000, 5_000);
        Assert.Equal(WorkspaceRunStatus.Completed, agent.Run.Status);
    }

    [Fact]
    public async Task Ends_clearly_when_the_model_is_unloaded_or_too_slow()
    {
        using var unloaded = new Agent();
        unloaded.Model.Throws(() =>
        {
            unloaded.Loaded = () => throw new WorkspaceException(409, "No model is loaded.");
            return new HttpRequestException("connection refused (127.0.0.1:8080)");
        });
        await unloaded.RunAsync();
        Assert.Equal((WorkspaceRunStatus.Failed, "No model is loaded."), (unloaded.Run.Status, unloaded.Run.Error));

        using var slow = new Agent();
        slow.Model.Throws(() => new TaskCanceledException("timeout"));
        await slow.RunAsync();
        Assert.Equal((WorkspaceRunStatus.Failed, "The model took too long to answer."), (slow.Run.Status, slow.Run.Error));
    }

    [Theory]
    [InlineData("short request")]
    [InlineData("অনুগ্রহ করে একটি ওয়েব পেজ তৈরি করুন। ")]
    public async Task Prompt_and_answer_always_fit_in_the_context(string request)
    {
        using var agent = new Agent(string.Concat(Enumerable.Repeat(request, 20)));
        for (var i = 0; i < 300; i++)
            agent.Ws.Put($"folder/some-longer-file-name-{i}.txt", "x");
        agent.Ws.Put("a.js", new string('x', 6_000));
        agent.Model.Says("ACTION: LIST\nPATH: folder").Says("ACTION: READ\nPATH: a.js").Says(Done);

        await agent.RunAsync();

        Assert.All(agent.Model.Calls, call => Assert.InRange(
            WorkspacePromptBuilder.EstimateTokens(call.System) + WorkspacePromptBuilder.EstimateTokens(call.User) + call.MaxTokens,
            0, 8_192));
        Assert.All(agent.Model.Calls, call => Assert.InRange(call.MaxTokens, 2_000, 4_096));
    }

    [Fact]
    public async Task A_request_that_cannot_fit_ends_with_a_clear_message()
    {
        using var agent = new Agent(new string('x', 40_000));

        await agent.RunAsync();

        Assert.Equal(WorkspaceRunStatus.Failed, agent.Run.Status);
        Assert.Contains("does not fit in the model's context", agent.Run.Error);
        Assert.Empty(agent.Model.Calls);
    }

    [Fact]
    public async Task Drops_a_repeated_project_name_unless_that_folder_exists()
    {
        using var agent = new Agent();
        agent.Model.Says(Write("app-one/a.txt", "a\n")).Says(Done);
        await agent.RunAsync();
        Assert.Equal(["a.txt"], agent.Ws.ProjectFiles());

        using var nested = new Agent();
        nested.Ws.Put("app-one/page.tsx", "x\n");
        nested.Model.Says(Write("app-one/b.txt", "b\n")).Says(Done);
        await nested.RunAsync();
        Assert.Equal(["app-one/b.txt", "app-one/page.tsx"], nested.Ws.ProjectFiles());
    }

    [Theory]
    [InlineData("ACTION: DELETE\nPATH: .")]
    [InlineData("ACTION: DELETE\nPATH: ..")]
    [InlineData("ACTION: MOVE\nPATH: .\nTO: x")]
    [InlineData("ACTION: MOVE\nPATH: a.txt\nTO: ../b.txt")]
    [InlineData("ACTION: WRITE\nPATH: ../b.txt\nCONTENT:\nx\n<<<END>>>")]
    [InlineData("ACTION: WRITE\nPATH: C:\\b.txt\nCONTENT:\nx\n<<<END>>>")]
    public async Task Cannot_leave_or_remove_the_project(string reply)
    {
        using var agent = new Agent();
        agent.Ws.Put("a.txt", "a");
        agent.Model.Says(reply).Says(Done);

        await agent.RunAsync();

        Assert.Contains("ERROR:", agent.Model.Calls[1].User);
        Assert.Equal(["a.txt"], agent.Ws.ProjectFiles());
        Assert.Equal(["app-one"], Directory.GetFileSystemEntries(agent.Ws.Root).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Errors_do_not_show_the_folders_of_the_server()
    {
        using var agent = new Agent();
        agent.Ws.Put("a.txt", "a");
        agent.Ws.Changes.BeforeSave = () => throw new IOException($"Disk error on '{agent.Ws.Absolute("a.txt")}'");
        agent.Model.Says("ACTION: DELETE\nPATH: a.txt").Says(Done);

        await agent.RunAsync();

        Assert.Contains("ERROR: Disk error on 'app-one", agent.Model.Calls[1].User);
        Assert.DoesNotContain(agent.Ws.Root, agent.Model.Calls[1].User);
    }
}
