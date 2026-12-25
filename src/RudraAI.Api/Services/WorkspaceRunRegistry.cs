using System.Collections.Concurrent;
using System.Threading.Channels;

namespace RudraAI.Api.Services;

public sealed record WorkspaceEvent(string Type, object? Payload = null, string? Text = null);

/// <summary>
/// In-memory hub for live workspace runs: subscribers, cancellation, plan approval,
/// and a small replay buffer. Persisted steps live in the database; this only carries
/// the live signal so a run can continue while the browser is away.
/// </summary>
public sealed class WorkspaceRunRegistry
{
    private sealed class RunState
    {
        public readonly object Gate = new();
        public CancellationTokenSource? Cancellation;
        public TaskCompletionSource<bool> PlanApproval = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<Channel<WorkspaceEvent>> Subscribers = [];
        public readonly Queue<WorkspaceEvent> Recent = new();
        public bool Terminal;
    }

    private readonly ConcurrentDictionary<Guid, RunState> _runs = new();

    private RunState State(Guid runId) => _runs.GetOrAdd(runId, _ => new RunState());

    public CancellationToken Begin(Guid runId, CancellationToken applicationStopping)
    {
        var state = State(runId);
        lock (state.Gate)
        {
            state.Terminal = false;
            state.PlanApproval = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            state.Cancellation?.Dispose();
            state.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(applicationStopping);
            return state.Cancellation.Token;
        }
    }

    public void Cancel(Guid runId)
    {
        var state = State(runId);
        lock (state.Gate)
        {
            state.PlanApproval.TrySetResult(false);
            state.Cancellation?.Cancel();
        }
    }

    public void ApprovePlan(Guid runId)
    {
        var state = State(runId);
        lock (state.Gate)
        {
            state.PlanApproval.TrySetResult(true);
        }
    }

    /// <summary>Returns false when the approval window closes or the run is cancelled.</summary>
    public async Task<bool> WaitForPlanApprovalAsync(Guid runId, TimeSpan timeout, CancellationToken ct)
    {
        var state = State(runId);
        var approval = state.PlanApproval.Task;
        var timeoutTask = Task.Delay(timeout, ct);
        var winner = await Task.WhenAny(approval, timeoutTask);
        if (winner == approval)
            return await approval;

        ct.ThrowIfCancellationRequested();
        return false;
    }

    public void Publish(Guid runId, WorkspaceEvent ev)
    {
        var state = State(runId);
        lock (state.Gate)
        {
            state.Recent.Enqueue(ev);
            while (state.Recent.Count > 300)
                state.Recent.Dequeue();

            for (var i = state.Subscribers.Count - 1; i >= 0; i--)
            {
                if (!state.Subscribers[i].Writer.TryWrite(ev))
                {
                    state.Subscribers[i].Writer.TryComplete();
                    state.Subscribers.RemoveAt(i);
                }
            }
        }
    }

    public (ChannelReader<WorkspaceEvent> Reader, IDisposable Subscription) Subscribe(Guid runId)
    {
        var channel = Channel.CreateBounded<WorkspaceEvent>(new BoundedChannelOptions(1_000)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        var state = State(runId);
        lock (state.Gate)
        {
            state.Subscribers.Add(channel);
        }

        return (channel.Reader, new Subscription(state, channel));
    }

    public void Complete(Guid runId)
    {
        var state = State(runId);
        lock (state.Gate)
        {
            state.Terminal = true;
            foreach (var subscriber in state.Subscribers)
                subscriber.Writer.TryComplete();
            state.Subscribers.Clear();
            state.Cancellation?.Dispose();
            state.Cancellation = null;
        }
    }

    public bool IsTerminal(Guid runId)
        => _runs.TryGetValue(runId, out var state) && state.Terminal;

    private sealed class Subscription(RunState state, Channel<WorkspaceEvent> channel) : IDisposable
    {
        public void Dispose()
        {
            lock (state.Gate)
                state.Subscribers.Remove(channel);
        }
    }
}
