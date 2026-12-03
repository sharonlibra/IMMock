using System.Text.Json;
using System.Text.Json.Nodes;
using IMMock.App;
using IMMock.Infrastructure;

namespace IMMock.Endpoints;

/// <summary>
/// 飞书开放平台接口 Mock（仅覆盖 AskForm 实际调用的出站接口）。
/// </summary>
public static class FeishuEndpoints
{
    private const string Platform = "feishu";

    public static IEndpointRouteBuilder MapFeishuEndpoints(this IEndpointRouteBuilder app)
    {
        // 同时支持官方路径和 /feishu 前缀路径，避免与其他平台的接口名冲突
        MapFeishuRoutes(app, string.Empty);
        MapFeishuRoutes(app, "/feishu");
        return app;
    }

    private static void MapFeishuRoutes(IEndpointRouteBuilder app, string prefix)
    {
        // ---------- 令牌 ----------
        app.MapPost(prefix + "/open-apis/auth/v3/tenant_access_token/internal", IssueTenantToken);
        app.MapPost(prefix + "/open-apis/auth/v3/app_access_token/internal", IssueAppToken);

        // ---------- 发送 / 撤回消息 ----------
        app.MapPost(prefix + "/open-apis/im/v1/messages", SendMessage);
        app.MapDelete(prefix + "/open-apis/im/v1/messages/{messageId}", RecallMessage);

        // ---------- 任务 ----------
        app.MapPost(prefix + "/open-apis/task/v1/tasks", CreateTask);
        app.MapPatch(prefix + "/open-apis/task/v1/tasks/{taskId}", PatchTask);
        app.MapPost(prefix + "/open-apis/task/v1/tasks/{taskId}/complete", CompleteTask);
        app.MapPost(prefix + "/open-apis/task/v1/tasks/{taskId}/uncomplete", UncompleteTask);
        app.MapDelete(prefix + "/open-apis/task/v1/tasks/{taskId}", DeleteTask);
    }

    private static async Task<IResult> IssueTenantToken(
        HttpContext http,
        TokenService tokens,
        RequestStats stats)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var appId = request.Get("app_id") ?? "";
        if (string.IsNullOrWhiteSpace(appId))
            return PlatformResponses.FeishuError(10003, "app_id is required");

        var (token, expiresIn) = tokens.Issue(Platform, appId);
        stats.TokensIssued();

        return Results.Json(new Dictionary<string, object?>
        {
            ["code"] = 0,
            ["msg"] = "ok",
            ["tenant_access_token"] = token,
            ["expire"] = expiresIn
        }, JsonDefaults.Web);
    }

    private static async Task<IResult> IssueAppToken(
        HttpContext http,
        TokenService tokens,
        RequestStats stats)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var appId = request.Get("app_id") ?? "";
        if (string.IsNullOrWhiteSpace(appId))
            return PlatformResponses.FeishuError(10003, "app_id is required");

        var (token, expiresIn) = tokens.Issue(Platform, appId);
        stats.TokensIssued();

        return Results.Json(new Dictionary<string, object?>
        {
            ["code"] = 0,
            ["msg"] = "ok",
            ["app_access_token"] = token,
            ["expire"] = expiresIn
        }, JsonDefaults.Web);
    }

    private static async Task<IResult> SendMessage(
        HttpContext http,
        TokenService tokens,
        MessageStore messages)
    {
        var auth = CheckAuth(http, tokens);
        if (auth is not null) return auth;

        var request = await ParsedRequest.ReadAsync(http.Request);
        var receiveId = request.Get("receive_id");
        var msgType = request.Get("msg_type");
        var content = request.Get("content");
        var receiveIdType = http.Request.Query["receive_id_type"].ToString();

        if (string.IsNullOrWhiteSpace(receiveId))
            return PlatformResponses.FeishuError(230001, "receive_id is required");
        if (string.IsNullOrWhiteSpace(msgType))
            return PlatformResponses.FeishuError(230001, "msg_type is required");
        if (content is null)
            return PlatformResponses.FeishuError(230001, "content is required");

        var messageId = NewId("om_");
        var appId = tokens.GetAppId(ReadBearer(http));
        var normalized = MessageNormalizer.Feishu(msgType, content);

        var record = messages.Add(r =>
        {
            r.Platform = Platform;
            r.Api = "im.v1.messages";
            r.AppId = appId;
            r.Recipients = string.IsNullOrWhiteSpace(receiveIdType)
                ? receiveId
                : $"{receiveId} ({receiveIdType})";
            r.Kind = normalized.Kind;
            r.Title = normalized.Title;
            r.Summary = normalized.Summary;
            r.Payload = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["receive_id"] = receiveId,
                ["receive_id_type"] = receiveIdType,
                ["msg_type"] = msgType,
                ["content"] = content
            }, JsonDefaults.Pretty);
            r.Url = normalized.Url;
            r.ButtonText = normalized.ButtonText;
            r.MediaId = normalized.MediaId;
            r.MessageId = messageId;
            r.Request = request.RawRequestJson();
        });

        var response = new Dictionary<string, object?>
        {
            ["code"] = 0,
            ["msg"] = "ok",
            ["data"] = new Dictionary<string, object?>
            {
                ["message_id"] = messageId,
                ["msg_type"] = msgType,
                ["create_time"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString()
            }
        };

        SaveResponse(messages, record.Id, response);
        return Results.Json(response, JsonDefaults.Web);
    }

    private static IResult RecallMessage(
        HttpContext http,
        string messageId,
        TokenService tokens,
        MessageStore messages)
    {
        var auth = CheckAuth(http, tokens);
        if (auth is not null) return auth;

        var updated = messages.UpdateByMessageId(Platform, messageId, r =>
        {
            r.Recalled = true;
            r.Status = "recalled";
        });

        if (updated is null)
            return PlatformResponses.FeishuError(230002, "message not found");

        return PlatformResponses.FeishuOkRaw(new Dictionary<string, object?>
        {
            ["code"] = 0,
            ["msg"] = "ok",
            ["data"] = new Dictionary<string, object?>
            {
                ["message_id"] = messageId
            }
        });
    }

    private static async Task<IResult> CreateTask(
        HttpContext http,
        TokenService tokens,
        MessageStore messages)
    {
        var auth = CheckAuth(http, tokens);
        if (auth is not null) return auth;

        var request = await ParsedRequest.ReadAsync(http.Request);
        var body = request.Json as JsonObject ?? new JsonObject();
        var taskId = NewId("task_");
        var normalized = MessageNormalizer.FeishuTask(body);

        var record = messages.Add(r =>
        {
            r.Platform = Platform;
            r.Api = "task.v1.tasks.create";
            r.AppId = tokens.GetAppId(ReadBearer(http));
            r.Recipients = JoinNode(body["follower_ids"]);
            r.Kind = "task";
            r.Title = normalized.Title;
            r.Summary = normalized.Summary;
            r.Payload = JsonSerializer.Serialize(body, JsonDefaults.Pretty);
            r.Url = normalized.Url;
            r.TaskId = taskId;
            r.MessageId = taskId;
            r.Request = request.RawRequestJson();
        });

        var response = new Dictionary<string, object?>
        {
            ["code"] = 0,
            ["msg"] = "ok",
            ["data"] = new Dictionary<string, object?>
            {
                ["task"] = new Dictionary<string, object?>
                {
                    ["id"] = taskId,
                    ["summary"] = normalized.Title,
                    ["description"] = normalized.Summary,
                    ["complete_time"] = "0"
                }
            }
        };

        SaveResponse(messages, record.Id, response);
        return Results.Json(response, JsonDefaults.Web);
    }

    private static async Task<IResult> PatchTask(
        HttpContext http,
        string taskId,
        TokenService tokens,
        MessageStore messages)
    {
        var auth = CheckAuth(http, tokens);
        if (auth is not null) return auth;

        var request = await ParsedRequest.ReadAsync(http.Request);
        var body = request.Json as JsonObject ?? new JsonObject();
        var taskNode = body["task"] as JsonObject ?? body;

        var merged = new JsonObject();
        messages.UpdateByTaskId(Platform, taskId, r =>
        {
            try { merged = JsonNode.Parse(r.Payload) as JsonObject ?? new JsonObject(); }
            catch { merged = new JsonObject(); }

            // 只更新本次提交的字段，未提交的字段（如 due）保留原值
            foreach (var pair in taskNode) merged[pair.Key] = pair.Value?.DeepClone();

            var normalized = MessageNormalizer.FeishuTask(merged);
            r.Title = normalized.Title;
            r.Summary = normalized.Summary;
            r.Payload = merged.ToJsonString(JsonDefaults.Pretty);
            r.Url = normalized.Url;
        });

        var responseTitle = MessageNormalizer.FeishuTask(merged).Title;
        return PlatformResponses.FeishuOk(new Dictionary<string, object?>
        {
            ["task"] = new Dictionary<string, object?>
            {
                ["id"] = taskId,
                ["summary"] = responseTitle
            }
        });
    }

    private static IResult CompleteTask(
        HttpContext http,
        string taskId,
        TokenService tokens,
        MessageStore messages)
    {
        var auth = CheckAuth(http, tokens);
        if (auth is not null) return auth;

        messages.UpdateByTaskId(Platform, taskId, r =>
        {
            r.Status = "completed";
            r.Summary = "任务已完成" + (string.IsNullOrEmpty(r.Summary) ? "" : " · " + r.Summary);
        });

        return PlatformResponses.FeishuOk();
    }

    private static IResult UncompleteTask(
        HttpContext http,
        string taskId,
        TokenService tokens,
        MessageStore messages)
    {
        var auth = CheckAuth(http, tokens);
        if (auth is not null) return auth;

        messages.UpdateByTaskId(Platform, taskId, r =>
        {
            r.Status = "accepted";
            r.Summary = r.Summary.Replace("任务已完成 · ", "");
        });

        return PlatformResponses.FeishuOk();
    }

    private static IResult DeleteTask(
        HttpContext http,
        string taskId,
        TokenService tokens,
        MessageStore messages)
    {
        var auth = CheckAuth(http, tokens);
        if (auth is not null) return auth;

        messages.UpdateByTaskId(Platform, taskId, r => r.Status = "deleted");
        return PlatformResponses.FeishuOk();
    }

    private static IResult? CheckAuth(HttpContext http, TokenService tokens)
    {
        var check = tokens.Verify(Platform, ReadBearer(http));
        return check.Ok ? null : PlatformResponses.FeishuTokenError(check);
    }

    private static string? ReadBearer(HttpContext http)
    {
        var header = http.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? header["Bearer ".Length..].Trim()
            : null;
    }

    private static void SaveResponse(MessageStore messages, long id, object response)
    {
        messages.Update(id, r => r.Response = JsonSerializer.Serialize(response, JsonDefaults.Pretty));
    }

    private static string JoinNode(JsonNode? node)
    {
        if (node is JsonArray array)
            return string.Join(", ", array.Select(x => ParsedRequest.NodeToString(x) ?? "").Where(x => x.Length > 0));

        return ParsedRequest.NodeToString(node) ?? "";
    }

    private static string NewId(string prefix) => prefix + Guid.NewGuid().ToString("N")[..20];
}