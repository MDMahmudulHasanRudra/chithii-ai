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
        var info = GC.GetGCMemoryInfo();
        var totalMb = info.TotalAvailableMemoryBytes / 1024d / 1024d;
        double? availableMb = null;
        double? load1 = null;

        if (OperatingSystem.IsLinux())
        {
            try
            {
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (!line.StartsWith("MemAvailable:")) continue;
                    var kb = double.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]);
                    availableMb = kb / 1024d;
                    break;
                }

                var load = File.ReadAllText("/proc/loadavg").Split(' ')[0];
                load1 = double.Parse(load, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (ex is IOException or FormatException or IndexOutOfRangeException)
            {
                // metrics are best-effort
            }
        }

        using var process = System.Diagnostics.Process.GetCurrentProcess();

        return new SystemMetrics(
            Os: RuntimeInformation.OSDescription,
            Framework: RuntimeInformation.FrameworkDescription,
            ProcessorCount: Environment.ProcessorCount,
            TotalMemoryMb: Math.Round(totalMb),
            AvailableMemoryMb: Math.Round(availableMb ?? totalMb),
            ProcessMemoryMb: Math.Round(process.WorkingSet64 / 1024d / 1024d),
            LoadAverage1m: load1,
            UptimeHours: Math.Round((DateTime.Now - process.StartTime).TotalHours, 1));
    }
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
