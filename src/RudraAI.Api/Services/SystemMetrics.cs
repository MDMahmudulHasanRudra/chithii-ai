using System.Globalization;
using System.Runtime.InteropServices;
using RudraAI.Api.Entities;
using RudraAI.Api.Data;

namespace RudraAI.Api.Services;

public sealed record SystemMetrics(
    string Os,
    string Framework,
    int ProcessorCount,
    double TotalMemoryMb,
    double AvailableMemoryMb,
    double ProcessMemoryMb,
    double? LoadAverage1m,
    double UptimeHours);

public static class SystemMetricsReader
{
    public static SystemMetrics Read()
    {
        // Outside Linux this is the physical memory. On Linux it is the GC's own heap limit, so it is replaced below.
        double totalBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var availableBytes = totalBytes;
        double? load1 = null;

        if (OperatingSystem.IsLinux())
        {
            try
            {
                var memory = ReadMemory(
                    File.ReadAllText("/proc/meminfo"),
                    ReadCgroup("memory.max"),
                    ReadCgroup("memory.current"),
                    ReadCgroup("memory.stat"));
                if (memory is { } bytes)
                    (totalBytes, availableBytes) = bytes;

                var load = File.ReadAllText("/proc/loadavg").Split(' ')[0];
                load1 = double.Parse(load, CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            {
                // metrics are best-effort
            }
        }

        using var process = System.Diagnostics.Process.GetCurrentProcess();

        return new SystemMetrics(
            Os: RuntimeInformation.OSDescription,
            Framework: RuntimeInformation.FrameworkDescription,
            ProcessorCount: Environment.ProcessorCount,
            TotalMemoryMb: Math.Round(totalBytes / 1024d / 1024d),
            AvailableMemoryMb: Math.Round(availableBytes / 1024d / 1024d),
            ProcessMemoryMb: Math.Round(process.WorkingSet64 / 1024d / 1024d),
            LoadAverage1m: load1,
            UptimeHours: Math.Round((DateTime.Now - process.StartTime).TotalHours, 1));
    }

    /// <summary>
    /// /proc/meminfo describes the whole host even inside a container, so a cgroup v2 memory limit,
    /// when there is one, caps both numbers. Page cache the kernel can drop does not count as used.
    /// </summary>
    internal static (double Total, double Available)? ReadMemory(
        string meminfo, string? limit, string? current, string? stat)
    {
        if (Field(meminfo, "MemTotal:") is not { } totalKb || Field(meminfo, "MemAvailable:") is not { } availableKb)
            return null;

        double total = totalKb * 1024d, available = availableKb * 1024d;

        // "max" means no limit.
        if (Number(limit) is { } max && max < total)
        {
            total = max;
            var used = (Number(current) ?? 0) - (Field(stat, "inactive_file") ?? 0);
            available = Math.Clamp(max - used, 0, Math.Min(available, max));
        }

        return (total, available);
    }

    private static string? ReadCgroup(string file)
    {
        var path = Path.Combine("/sys/fs/cgroup", file);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static long? Field(string? text, string name) =>
        text?.Split('\n')
            .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length > 1 && parts[0] == name)
            .Select(parts => Number(parts[1]))
            .FirstOrDefault();

    private static long? Number(string? text) =>
        long.TryParse(text, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
            CultureInfo.InvariantCulture, out var value) ? value : null;
}

public sealed class UsageLogger(RudraDbContext db)
{
    public async Task RecordAsync(
        string endpoint,
        int statusCode,
        int promptTokens,
        int completionTokens,
        int durationMs,
        Guid? apiKeyId = null,
        Guid? userId = null,
        Guid? modelId = null,
        CancellationToken ct = default)
    {
        db.UsageLogs.Add(new UsageLog
        {
            Endpoint = endpoint,
            StatusCode = statusCode,
            PromptTokens = promptTokens,
            CompletionTokens = completionTokens,
            TotalTokens = promptTokens + completionTokens,
            DurationMs = durationMs,
            ApiKeyId = apiKeyId,
            UserId = userId,
            ModelId = modelId
        });

        await db.SaveChangesAsync(ct);
    }
}
