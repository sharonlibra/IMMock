using System.Diagnostics;
using System.Text.Json;
using IMMock.App;

namespace IMMock.Infrastructure;

/// <summary>
/// 平台接口统一行为：可选延迟、随机 500。管理接口 / 静态页面不受影响。
/// </summary>
public sealed class MockBehaviorMiddleware
{
    private static readonly string[] PlatformPrefixes =
    {
        "/open-apis", "/topapi", "/v1.0", "/cgi-bin", "/gettoken", "/media/"
    };

    private readonly RequestDelegate _next;
    private readonly RequestStats _stats;
    private readonly MockSettingsStore _settings;

    public MockBehaviorMiddleware(RequestDelegate next, RequestStats stats, MockSettingsStore settings)
    {
        _next = next;
        _stats = stats;
        _settings = settings;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "/";
        var routePath = StripPlatformPrefix(path);

        if (!IsPlatformPath(routePath))
        {
            await _next(context);
            return;
        }

        var platform = PlatformOf(routePath);
        var settings = _settings.Current;
        var stopwatch = Stopwatch.StartNew();

        if (settings.MaxLatencyMs > 0)
        {
            var delay = settings.MinLatencyMs >= settings.MaxLatencyMs
                ? settings.MinLatencyMs
                : Random.Shared.Next(settings.MinLatencyMs, settings.MaxLatencyMs + 1);

            if (delay > 0)
            {
                try { await Task.Delay(delay, context.RequestAborted); }
                catch (OperationCanceledException) { return; }
            }
        }

        if (settings.FailureRate > 0 && Random.Shared.NextDouble() < settings.FailureRate)
        {
            await WriteInjectedFailure(context, routePath);
            stopwatch.Stop();
            _stats.RecordRequest(platform, stopwatch.Elapsed.TotalMilliseconds, error: true);
            return;
        }

        try
        {
            await _next(context);
        }
        finally
        {
            stopwatch.Stop();
            _stats.RecordRequest(platform, stopwatch.Elapsed.TotalMilliseconds, context.Response.StatusCode >= 400);
        }
    }

    private static bool IsPlatformPath(string path) =>
        PlatformPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>去掉 /feishu、/dingtalk、/wecom 前缀，便于统一做统计和故障注入。</summary>
    private static string StripPlatformPrefix(string path)
    {
        foreach (var prefix in new[] { "/feishu", "/dingtalk", "/wecom" })
        {
            if (path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                return path[prefix.Length..];
        }

        return path;
    }

    private static string? PlatformOf(string path)
    {
        if (path.StartsWith("/open-apis", StringComparison.OrdinalIgnoreCase)) return "feishu";
        if (path.StartsWith("/cgi-bin", StringComparison.OrdinalIgnoreCase)) return "wecom";
        if (path.StartsWith("/topapi", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/v1.0", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/gettoken", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/media/", StringComparison.OrdinalIgnoreCase)) return "dingtalk";
        return null;
    }

    private static async Task WriteInjectedFailure(HttpContext context, string path)
    {
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json; charset=utf-8";

        object body = path.StartsWith("/open-apis", StringComparison.OrdinalIgnoreCase)
            ? new Dictionary<string, object?> { ["code"] = 105000, ["msg"] = "internal error (injected)" }
            : path.StartsWith("/v1.0", StringComparison.OrdinalIgnoreCase)
                ? new Dictionary<string, object?>
                {
                    ["code"] = "InternalServerError",
                    ["message"] = "internal error (injected)",
                    ["requestid"] = Guid.NewGuid().ToString("N")
                }
                : new Dictionary<string, object?> { ["errcode"] = -1, ["errmsg"] = "internal error (injected)" };

        await context.Response.WriteAsync(JsonSerializer.Serialize(body, JsonDefaults.Compact));
    }
}