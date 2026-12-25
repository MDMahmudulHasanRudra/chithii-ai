using System.Threading.Channels;

namespace RudraAI.Api.Services;

/// <summary>
/// Serial queue for workspace runs. One run executes at a time so the single local model
/// and the workspace folder are never driven by two loops at once.
/// </summary>
public sealed class WorkspaceRunQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });

    public ChannelReader<Guid> Reader => _channel.Reader;

    public bool Enqueue(Guid runId) => _channel.Writer.TryWrite(runId);
}
