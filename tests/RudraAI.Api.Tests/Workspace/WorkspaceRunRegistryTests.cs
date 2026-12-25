using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Workspace;

public class WorkspaceRunRegistryTests
{
    private readonly WorkspaceRunRegistry _registry = new();
    private readonly Guid _run = Guid.NewGuid();

    private static WorkspaceEvent Step(int index) => new("step", new { index }, StepIndex: index);

    [Fact]
    public async Task A_listener_gets_every_event_and_then_the_end()
    {
        _registry.Begin(_run, default);
        var (reader, subscription) = _registry.Subscribe(_run);
        using (subscription)
        {
            _registry.Publish(_run, Step(0));
            _registry.Publish(_run, new WorkspaceEvent("done"));
            _registry.Complete(_run);

            Assert.Equal(["step", "done"], await reader.ReadAllAsync().Select(e => e.Type).ToListAsync());
        }
    }

    [Fact]
    public void Finished_and_unwatched_runs_are_forgotten()
    {
        _registry.Begin(_run, default);
        _registry.Subscribe(_run).Subscription.Dispose();
        Assert.Equal(1, _registry.Count);
        _registry.Complete(_run);
        Assert.Equal(0, _registry.Count);

        // A browser that opens an old run, and events or a cancel for it, leave nothing behind.
        var late = _registry.Subscribe(_run).Subscription;
        _registry.Publish(_run, Step(1));
        late.Dispose();
        Assert.False(_registry.Cancel(_run));
        Assert.False(_registry.ApprovePlan(_run, "[]"));
        Assert.Equal(0, _registry.Count);
    }

    [Fact]
    public async Task A_slow_listener_loses_live_text_but_no_steps()
    {
        _registry.Begin(_run, default);
        var (reader, _) = _registry.Subscribe(_run);

        _registry.Publish(_run, Step(0));
        for (var i = 0; i < 5_000; i++)
            _registry.Publish(_run, new WorkspaceEvent("delta", Text: "x"));
        _registry.Publish(_run, Step(1));
        _registry.Complete(_run);

        var events = await reader.ReadAllAsync().ToListAsync();
        Assert.Equal([0, 1], events.Where(e => e.Type == "step").Select(e => e.StepIndex!.Value));
        Assert.InRange(events.Count, 3, 1_010);
    }

    [Fact]
    public void Cancel_stops_only_an_executing_run()
    {
        Assert.False(_registry.Cancel(_run));

        var token = _registry.Begin(_run, default);
        Assert.False(_registry.IsCancelled(_run));
        Assert.True(_registry.Cancel(_run));
        Assert.True(_registry.Cancel(_run));
        Assert.True(token.IsCancellationRequested);
        Assert.True(_registry.IsCancelled(_run));
    }

    [Fact]
    public async Task Cancel_ends_the_wait_for_a_plan_as_a_cancel()
    {
        var token = _registry.Begin(_run, default);
        var wait = _registry.WaitForPlanApprovalAsync(_run, TimeSpan.FromMinutes(1), token);

        _registry.Cancel(_run);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }

    [Fact]
    public async Task The_first_approval_counts_also_when_it_comes_before_the_wait()
    {
        var token = _registry.Begin(_run, default);

        Assert.True(_registry.ApprovePlan(_run, "first"));
        Assert.True(_registry.ApprovePlan(_run, "second"));

        Assert.Equal("first", await _registry.WaitForPlanApprovalAsync(_run, TimeSpan.FromMinutes(1), token));
    }

    [Fact]
    public async Task No_approval_in_time_gives_nothing()
        => Assert.Null(await _registry.WaitForPlanApprovalAsync(_run, TimeSpan.FromMilliseconds(20), _registry.Begin(_run, default)));

    [Fact]
    public void The_step_index_is_not_sent_to_the_browser()
        => Assert.DoesNotContain("tepIndex", System.Text.Json.JsonSerializer.Serialize(Step(3)));
}
