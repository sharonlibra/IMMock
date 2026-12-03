using System.Text.Json;
using IMMock.App;
using IMMock.Infrastructure;

namespace IMMock.Endpoints;

/// <summary>Web 界面使用的管理接口。</summary>
public static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/health", (RequestStats stats) => Results.Json(new
        {
            status = "ok",
            version = typeof(AdminEndpoints).Assembly.GetName().Version?.ToString() ?? "1.0.0",
            stats = stats.Snapshot()
        }, JsonDefaults.Web));

        app.MapGet("/api/stats", (RequestStats stats) => Results.Json(stats.Snapshot(), JsonDefaults.Web));

        app.MapGet("/api/messages", (string? platform, string? q, long? afterId, int? limit, MessageStore messages) =>
        {
            if (!IsPlatform(platform)) return Results.BadRequest(new { error = "unknown platform" });
            var result = messages.Query(platform, q, afterId ?? 0, limit ?? 200);
            return Results.Json(result, JsonDefaults.Web);
        });

        app.MapGet("/api/messages/{id:long}", (long id, MessageStore messages) =>
        {
            var message = messages.Get(id);
            return message is null ? Results.NotFound(new { error = "message not found" }) : Results.Json(message, JsonDefaults.Web);
        });

        app.MapDelete("/api/messages/{id:long}", (long id, MessageStore messages) =>
            messages.Delete(id) ? Results.Ok(new { deleted = true }) : Results.NotFound(new { error = "message not found" }));

        app.MapPost("/api/messages/clear", (MessageStore messages) =>
        {
            messages.Clear();
            return Results.Ok(new { cleared = true });
        });

        app.MapGet("/api/settings", (MockSettingsStore settings) =>
            Results.Json(settings.Snapshot(), JsonDefaults.Web));

        app.MapPut("/api/settings", async (HttpContext http, MockSettingsStore settings) =>
        {
            var request = await ParsedRequest.ReadAsync(http.Request);
            if (request.Json is null) return Results.BadRequest(new { error = "invalid JSON body" });

            MockSettings? incoming;
            try { incoming = request.Json.Deserialize<MockSettings>(JsonDefaults.Web); }
            catch { return Results.BadRequest(new { error = "invalid settings" }); }

            if (incoming is null) return Results.BadRequest(new { error = "invalid settings" });
            var applied = settings.Update(incoming);
            return Results.Json(applied, JsonDefaults.Web);
        });

        app.MapGet("/api/tokens", (TokenService tokens, MockSettingsStore settings) =>
        {
            var snapshot = tokens.Snapshot();
            return Results.Json(new
            {
                items = snapshot.Select(t => new
                {
                    t.Token,
                    t.Platform,
                    t.AppId,
                    t.IssuedAt,
                    t.ExpiresAt,
                    t.Revoked,
                    t.RemainingSeconds
                }),
                defaults = new
                {
                    feishu = settings.Current.Platform("feishu").TokenTtlSeconds,
                    dingtalk = settings.Current.Platform("dingtalk").TokenTtlSeconds,
                    wecom = settings.Current.Platform("wecom").TokenTtlSeconds
                }
            }, JsonDefaults.Web);
        });

        app.MapPost("/api/tokens/expire", async (HttpContext http, TokenService tokens) =>
        {
            var request = await ParsedRequest.ReadAsync(http.Request);
            var platform = request.Get("platform");
            if (!string.IsNullOrWhiteSpace(platform) && !IsPlatform(platform))
                return Results.BadRequest(new { error = "unknown platform" });

            var count = tokens.ExpireAll(string.IsNullOrWhiteSpace(platform) ? null : platform);
            return Results.Ok(new { expired = count });
        });

        app.MapPost("/api/tokens/revoke", async (HttpContext http, TokenService tokens) =>
        {
            var request = await ParsedRequest.ReadAsync(http.Request);
            var token = request.Get("token");
            if (string.IsNullOrWhiteSpace(token)) return Results.BadRequest(new { error = "token is required" });

            return tokens.Revoke(token) ? Results.Ok(new { revoked = true }) : Results.BadRequest(new { error = "invalid token" });
        });

        app.MapGet("/api/media/{id}", (string id, MediaStore media) =>
        {
            var item = media.Get(id);
            return item is null
                ? Results.NotFound(new { error = "media not found" })
                : Results.File(item.Content, item.ContentType);
        });

        app.MapGet("/api/export", (MessageStore messages) =>
        {
            var json = JsonSerializer.Serialize(messages.Snapshot(), JsonDefaults.Pretty);
            var bytes = System.Text.Encoding.UTF8.GetBytes(json);
            return Results.File(bytes, "application/json; charset=utf-8", $"immock-messages-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        });

        return app;
    }

    private static bool IsPlatform(string? platform) =>
        string.IsNullOrWhiteSpace(platform) || platform is "feishu" or "dingtalk" or "wecom";
}