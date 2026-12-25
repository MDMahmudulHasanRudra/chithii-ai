using Microsoft.Extensions.Caching.Memory;

namespace RudraAI.Api.Auth;

/// <summary>Counts events per key in fixed windows. In memory only, so a restart clears it.</summary>
public sealed class WindowCounter(IMemoryCache cache, TimeProvider time)
{
    private sealed class Window(DateTimeOffset ends)
    {
        public DateTimeOffset Ends { get; } = ends;
        public int Count { get; set; }
    }

    private readonly Lock _gate = new();

    /// <summary>Counts one event. Null while within the limit, otherwise the time until the window ends.</summary>
    public TimeSpan? Hit(string key, int limit, TimeSpan length)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            if (!cache.TryGetValue(key, out Window? window) || window is null || window.Ends <= now)
            {
                window = new Window(now + length);
                cache.Set(key, window, length);
            }

            if (window.Count >= limit)
                return window.Ends - now;

            window.Count++;
            return null;
        }
    }

    public void Reset(string key)
    {
        lock (_gate)
        {
            cache.Remove(key);
        }
    }

    /// <summary>Whole seconds for a Retry-After header, never below 1.</summary>
    public static int Seconds(TimeSpan wait) => Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
}
