using System.Collections.Concurrent;

namespace IMMock.App;

/// <summary>简单的运行统计，展示在界面底部。</summary>
public sealed class RequestStats
{
    private readonly ConcurrentDictionary<string, long> _platformRequests = new(StringComparer.OrdinalIgnoreCase);
    private long _total;
    private long _errors;
    private long _tokensIssued;
    private long _latencyMs;
    private long _latencySamples;
    private long _maxLatencyMs;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    public void RecordRequest(string? platform, double elapsedMs, bool error)
    {
        Interlocked.Increment(ref _total);
        if (!string.IsNullOrEmpty(platform))
            _platformRequests.AddOrUpdate(platform, 1, (_, value) => value + 1);

        if (error) Interlocked.Increment(ref _errors);

        var ms = (long)Math.Round(elapsedMs);
        Interlocked.Add(ref _latencyMs, ms);
        Interlocked.Increment(ref _latencySamples);

        long current;
        while (ms > (current = Volatile.Read(ref _maxLatencyMs)))
        {
            if (Interlocked.CompareExchange(ref _maxLatencyMs, ms, current) == current) break;
        }
    }

    public void TokensIssued() => Interlocked.Increment(ref _tokensIssued);

    public object Snapshot()
    {
        var samples = Interlocked.Read(ref _latencySamples);
        return new
        {
            uptimeSeconds = (long)(DateTimeOffset.UtcNow - _startedAt).TotalSeconds,
            startedAt = _startedAt,
            totalRequests = Interlocked.Read(ref _total),
            errors = Interlocked.Read(ref _errors),
            tokensIssued = Interlocked.Read(ref _tokensIssued),
            avgLatencyMs = samples == 0 ? 0 : Math.Round(Interlocked.Read(ref _latencyMs) / (double)samples, 2),
            maxLatencyMs = Interlocked.Read(ref _maxLatencyMs),
            platforms = new
            {
                feishu = _platformRequests.TryGetValue("feishu", out var f) ? f : 0,
                dingtalk = _platformRequests.TryGetValue("dingtalk", out var d) ? d : 0,
                wecom = _platformRequests.TryGetValue("wecom", out var w) ? w : 0
            }
        };
    }
}