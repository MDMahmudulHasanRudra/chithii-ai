using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace RudraAI.Api.Services;

/// <param name="StepIndex">Index of the saved step this event carries, so a new listener can skip steps it already has.</param>
public sealed record WorkspaceEvent(
    string Type,
    object? Payload = null,
    string? Text = null,
    [property: JsonIgnore] int? StepIndex = null);

/// <summary>
/// In-memory hub for live workspace runs: subscribers, cancellation and plan approval.
/// Persisted steps live in the database; this only carries the live signal so a run can
/// continue while the browser is away. A run is kept only while it executes or is watched.
/// </summary>
public sealed class WorkspaceRunRegistry
{
    // A browser that falls this far behind misses live text, but never steps or the end of the run.
    private const int MaxWaitingEvents = 1_000;

    private sealed class RunState
    {
        public CancellationTokenSource? Cancellation;
        public bool Cancelled;
        public TaskCompletionSource<string> PlanApproval = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<Channel<WorkspaceEvent>> Subscribers = [];
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, RunState> _runs = [];

    /// <summary>Runs held in memory.</summary>
    internal int Count
    {
        get { lock (_gate) return _runs.Count; }
    }

    public CancellationToken Begin(Guid runId, CancellationToken applicationStopping)
    {
        lock (_gate)
        {
            var state = GetOrAdd(runId);
            state.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(applicationStopping);
            return state.Cancellation.Token;
        }
    }

    /// <summary>Stops an executing run. Returns false when it is not executing, so the caller has to end it.</summary>
    public bool Cancel(Guid runId)
    {
        CancellationTokenSource cancellation;
        lock (_gate)
        {
            if (!_runs.TryGetValue(runId, out var state) || state.Cancellation is null)
                return false;
            state.Cancelled = true;
            cancellation = state.Cancellation;
        }

        try
        {
            // Outside the lock: this can run code of the agent, which publishes events.
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The run ended at this moment.
        }
        return true;
    }

    /// <summary>True when the user stopped the run, as opposed to the API shutting down.</summary>
    public bool IsCancelled(Guid runId)
    {
        lock (_gate)
            return _runs.TryGetValue(runId, out var state) && state.Cancelled;
    }

    /// <summary>Approves the plan as it is saved now. Approving twice changes nothing. False when the run is not executing.</summary>
    public bool ApprovePlan(Guid runId, string planJson)
    {
        lock (_gate)
        {
            if (!_runs.TryGetValue(runId, out var state) || state.Cancellation is null)
                return false;
            state.PlanApproval.TrySetResult(planJson);
            return true;
        }
    }

    /// <summary>Returns the approved plan, or null when the approval window closes. Throws when the run is cancelled.</summary>
    public async Task<string?> WaitForPlanApprovalAsync(Guid runId, TimeSpan timeout, CancellationToken ct)
    {
        Task<string> approval;
        lock (_gate)
            approval = GetOrAdd(runId).PlanApproval.Task;

        try
        {
            return await approval.WaitAsync(timeout, ct);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    public void Publish(Guid runId, WorkspaceEvent ev)
    {
        lock (_gate)
        {
            if (!_runs.TryGetValue(runId, out var state))
                return;

            foreach (var subscriber in state.Subscribers)
            {
                if (ev.Type != "delta" || subscriber.Reader.Count < MaxWaitingEvents)
                    subscriber.Writer.TryWrite(ev);
            }
        }
    }

    public (ChannelReader<WorkspaceEvent> Reader, IDisposable Subscription) Subscribe(Guid runId)
    {
        var channel = Channel.CreateUnbounded<WorkspaceEvent>();
        lock (_gate)
        {
            var state = GetOrAdd(runId);
            state.Subscribers.Add(channel);
            return (channel.Reader, new Subscription(this, runId, state, channel));
        }
    }

    /// <summary>Ends the live streams of a run and forgets it. Subscribers still get the events already sent.</summary>
    public void Complete(Guid runId)
    {
        lock (_gate)
        {
            if (!_runs.Remove(runId, out var state))
                return;

            foreach (var subscriber in state.Subscribers)
                subscriber.Writer.TryComplete();
            state.Cancellation?.Dispose();
        }
    }

    private RunState GetOrAdd(Guid runId)
    {
        if (!_runs.TryGetValue(runId, out var state))
            _runs[runId] = state = new RunState();
        return state;
    }

    private void Unsubscribe(Guid runId, RunState state, Channel<WorkspaceEvent> channel)
    {
        lock (_gate)
        {
            state.Subscribers.Remove(channel);
            if (state.Subscribers.Count == 0 && state.Cancellation is null
                && _runs.TryGetValue(runId, out var current) && current == state)
                _runs.Remove(runId);
        }
    }

    private sealed class Subscription(
        WorkspaceRunRegistry registry, Guid runId, RunState state, Channel<WorkspaceEvent> channel) : IDisposable
    {
        public void Dispose() => registry.Unsubscribe(runId, state, channel);
    }
}
