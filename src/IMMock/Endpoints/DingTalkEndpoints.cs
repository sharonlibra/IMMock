using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IMMock.App;
using IMMock.Infrastructure;

namespace IMMock.Endpoints;

/// <summary>
/// 钉钉接口 Mock：覆盖 AskForm 使用的新旧两套 API。
/// 旧 API（oapi.dingtalk.com）：gettoken / 工作通知 / 发送结果 / 用户查询 / media。
/// 新 API（api.dingtalk.com）：oauth2 令牌 / 待办。
/// </summary>
public static class DingTalkEndpoints
{
    private const string Platform = "dingtalk";
    private static long _taskSeq = 100_000;
    private static readonly ConcurrentDictionary<long, string[]> _taskRecipients = new();

    public static IEndpointRouteBuilder MapDingTalkEndpoints(this IEndpointRouteBuilder app)
    {
        // 同时支持官方路径和 /dingtalk 前缀路径，避免与其他平台的接口名冲突
        MapDingTalkRoutes(app, string.Empty);
        MapDingTalkRoutes(app, "/dingtalk");
        return app;
    }

    private static void MapDingTalkRoutes(IEndpointRouteBuilder app, string prefix)
    {
        // ---------- 令牌 ----------
        app.MapPost(prefix + "/v1.0/oauth2/accessToken", AccessToken);
        app.MapPost(prefix + "/v1.0/oauth2/corpAccessToken", CorpAccessToken);
        app.MapPost(prefix + "/v1.0/oauth2/suiteAccessToken", SuiteAccessToken);
        app.MapPost(prefix + "/gettoken", GetToken);

        // ---------- 工作通知 ----------
        app.MapPost(prefix + "/topapi/message/corpconversation/asyncsend_v2", AsyncSend);
        app.MapPost(prefix + "/topapi/message/corpconversation/getsendresult", GetSendResult);

        // ---------- 用户 ----------
        app.MapPost(prefix + "/topapi/v2/user/getuserinfo", GetUserInfoByCode);
        app.MapPost(prefix + "/topapi/v2/user/getbymobile", GetUserByMobile);
        app.MapPost(prefix + "/topapi/v2/user/get", GetUser);

        // ---------- 媒体 ----------
        app.MapPost(prefix + "/media/upload", UploadMedia);

        // ---------- 待办（新版 API） ----------
        app.MapPost(prefix + "/v1.0/todo/users/{unionId}/tasks", CreateTodo);
        app.MapPut(prefix + "/v1.0/todo/users/{unionId}/tasks/{taskId}", UpdateTodo);
        app.MapDelete(prefix + "/v1.0/todo/users/{unionId}/tasks/{taskId}", DeleteTodo);

        // ---------- JSAPI ----------
        app.MapPost(prefix + "/v1.0/oauth2/jsapiTickets", JsapiTicket);
    }

    // =====================================================================
    // 令牌
    // =====================================================================

    private static async Task<IResult> AccessToken(
        HttpContext http, TokenService tokens, RequestStats stats)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var appKey = request.Get("appKey") ?? request.Get("appkey") ?? request.Get("app_key") ?? "";
        if (string.IsNullOrWhiteSpace(appKey))
            return PlatformResponses.DingTalkError(400, "appKey is required");

        var (token, expiresIn) = tokens.Issue(Platform, appKey);
        stats.TokensIssued();

        return Results.Json(new Dictionary<string, object?>
        {
            ["accessToken"] = token,
            ["expireIn"] = expiresIn
        }, JsonDefaults.Web);
    }

    private static async Task<IResult> CorpAccessToken(
        HttpContext http, TokenService tokens, RequestStats stats)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var suiteKey = request.Get("suiteKey") ?? "";
        var authCorpId = request.Get("authCorpId") ?? "";

        var (token, expiresIn) = tokens.Issue(Platform, string.IsNullOrEmpty(authCorpId) ? suiteKey : authCorpId);
        stats.TokensIssued();

        return Results.Json(new Dictionary<string, object?>
        {
            ["accessToken"] = token,
            ["expireIn"] = expiresIn
        }, JsonDefaults.Web);
    }

    private static async Task<IResult> SuiteAccessToken(
        HttpContext http, TokenService tokens, RequestStats stats)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var suiteKey = request.Get("suiteKey") ?? "";

        var (token, expiresIn) = tokens.Issue(Platform, suiteKey);
        stats.TokensIssued();

        return Results.Json(new Dictionary<string, object?>
        {
            ["accessToken"] = token,
            ["expireIn"] = expiresIn
        }, JsonDefaults.Web);
    }

    private static async Task<IResult> GetToken(
        HttpContext http, TokenService tokens, RequestStats stats)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var appKey = request.Get("appkey") ?? request.Get("appKey") ?? "";
        if (string.IsNullOrWhiteSpace(appKey))
            return PlatformResponses.DingTalkError(400, "appkey is required");

        var (token, expiresIn) = tokens.Issue(Platform, appKey);
        stats.TokensIssued();

        return Results.Json(new Dictionary<string, object?>
        {
            ["errcode"] = 0,
            ["errmsg"] = "ok",
            ["access_token"] = token,
            ["expires_in"] = expiresIn
        }, JsonDefaults.Web);
    }

    // =====================================================================
    // 工作通知
    // =====================================================================

    private static async Task<IResult> AsyncSend(
        HttpContext http, TokenService tokens, MessageStore messages)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var auth = CheckOapiAuth(tokens, request);
        if (auth is not null) return auth;

        var agentId = request.Get("agent_id") ?? "";
        var userIds = request.Get("userid_list") ?? "";
        var deptIds = request.Get("dept_id_list") ?? "";
        var toAllUser = string.Equals(request.Get("to_all_user"), "true", StringComparison.OrdinalIgnoreCase);
        var msgJson = request.Get("msg");

        if (string.IsNullOrWhiteSpace(msgJson))
            return PlatformResponses.DingTalkError(40035, "msg is required");

        var normalized = MessageNormalizer.DingTalk(msgJson);
        var taskId = Interlocked.Increment(ref _taskSeq);
        var taskUsers = userIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _taskRecipients[taskId] = taskUsers.Length > 0 ? taskUsers : new[] { "mock_user" };

        var recipients = !string.IsNullOrWhiteSpace(userIds)
            ? userIds
            : toAllUser
                ? "全部用户"
                : !string.IsNullOrWhiteSpace(deptIds)
                    ? "部门: " + deptIds
                    : "";

        var appId = tokens.GetAppId(request.Get("access_token"));
        var record = messages.Add(r =>
        {
            r.Platform = Platform;
            r.Api = "topapi.message.corpconversation.asyncsend_v2";
            r.AppId = appId;
            r.AgentId = agentId;
            r.Recipients = recipients;
            r.Kind = normalized.Kind;
            r.Title = normalized.Title;
            r.Summary = normalized.Summary;
            r.Payload = PrettyJson(msgJson);
            r.Url = normalized.Url;
            r.ButtonText = normalized.ButtonText;
            r.MediaId = normalized.MediaId;
            r.TaskId = taskId.ToString();
            r.Request = request.RawRequestJson();
        });

        var response = new Dictionary<string, object?>
        {
            ["errcode"] = 0,
            ["errmsg"] = "ok",
            ["task_id"] = taskId
        };

        messages.Update(record.Id, r => r.Response = JsonSerializer.Serialize(response, JsonDefaults.Pretty));
        return Results.Json(response, JsonDefaults.Web);
    }

    private static async Task<IResult> GetSendResult(
        HttpContext http, TokenService tokens)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var auth = CheckOapiAuth(tokens, request);
        if (auth is not null) return auth;

        _ = request.Get("agent_id");
        var recipients = new[] { "mock_user" };
        if (long.TryParse(request.Get("task_id"), out var taskId)
            && _taskRecipients.TryGetValue(taskId, out var taskUsers))
        {
            recipients = taskUsers;
        }

        // 模拟“已下发完成”。read_user_id_list 必须非空：钉钉 TopSdk 的 JSON 解析器
        // 只有在嵌套对象至少有一个非空数组时才会创建 send_result 对象，
        // 否则客户端会认为平台还没有返回结果。
        return Results.Json(new Dictionary<string, object?>
        {
            ["errcode"] = 0,
            ["errmsg"] = "ok",
            ["send_result"] = new Dictionary<string, object?>
            {
                ["invalid_user_id_list"] = Array.Empty<string>(),
                ["failed_user_id_list"] = Array.Empty<string>(),
                ["forbidden_user_id_list"] = Array.Empty<string>(),
                ["read_user_id_list"] = recipients,
                ["unread_user_id_list"] = Array.Empty<string>()
            }
        }, JsonDefaults.Web);
    }

    // =====================================================================
    // 用户
    // =====================================================================

    /// <summary>
    /// 免登码换 userid（钉钉 JSAPI dd.runtime.permission.requestAuthCode 拿到 code 后调用）。
    /// Mock 约定：直接把 code 当 userid 返回，测试时传 code=指定账号即可模拟任意用户；
    /// 返回的 userid 与 /topapi/v2/user/get 可串联（unionid 同为 StableId("un_", userid)）。
    /// </summary>
    private static async Task<IResult> GetUserInfoByCode(
        HttpContext http, TokenService tokens)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var auth = CheckOapiAuth(tokens, request);
        if (auth is not null) return auth;

        var code = request.Get("code");
        if (string.IsNullOrWhiteSpace(code))
            return PlatformResponses.DingTalkError(400, "code is required");

        var userId = code.Trim();
        var unionId = StableId("un_", userId);

        return PlatformResponses.DingTalkOk(new Dictionary<string, object?>
        {
            ["result"] = new Dictionary<string, object?>
            {
                ["userid"] = userId,
                ["device_id"] = "",
                ["sys"] = false,
                ["sys_level"] = 0,
                ["associated_unionid"] = unionId,
                ["name"] = "Mock User " + Tail(userId, 4)
            }
        });
    }

    private static async Task<IResult> GetUserByMobile(
        HttpContext http, TokenService tokens)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var auth = CheckOapiAuth(tokens, request);
        if (auth is not null) return auth;

        var mobile = request.Get("mobile");
        if (string.IsNullOrWhiteSpace(mobile))
            return PlatformResponses.DingTalkError(400, "mobile is required");

        var userId = StableId("u_", mobile);
        var unionId = StableId("un_", mobile);

        return PlatformResponses.DingTalkOk(new Dictionary<string, object?>
        {
            ["result"] = new Dictionary<string, object?>
            {
                ["userid"] = userId,
                ["unionid"] = unionId,
                ["name"] = "Mock User " + Tail(mobile, 4),
                ["mobile"] = mobile,
                ["exclusive_account_userid_list"] = Array.Empty<string>()
            }
        });
    }

    private static async Task<IResult> GetUser(
        HttpContext http, TokenService tokens)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var auth = CheckOapiAuth(tokens, request);
        if (auth is not null) return auth;

        var userId = request.Get("userid");
        if (string.IsNullOrWhiteSpace(userId))
            return PlatformResponses.DingTalkError(400, "userid is required");

        var unionId = StableId("un_", userId);

        return PlatformResponses.DingTalkOk(new Dictionary<string, object?>
        {
            ["result"] = new Dictionary<string, object?>
            {
                ["userid"] = userId,
                ["unionid"] = unionId,
                ["name"] = "Mock User " + Tail(userId, 4),
                ["avatar"] = "",
                ["mobile"] = "",
                ["email"] = "",
                ["title"] = "",
                ["job_number"] = "",
                ["manager_userid"] = "",
                ["dept_id_list"] = new[] { 1L },
                ["leader_in_dept"] = new[]
                {
                    new Dictionary<string, object?> { ["dept_id"] = 1L, ["leader"] = false }
                },
                ["role_list"] = Array.Empty<object>()
            }
        });
    }

    // =====================================================================
    // 媒体上传
    // =====================================================================

    private static async Task<IResult> UploadMedia(
        HttpContext http, TokenService tokens, MediaStore mediaStore)
    {
        var token = http.Request.Query["access_token"].FirstOrDefault();
        var check = tokens.Verify(Platform, token);
        if (!check.Ok) return PlatformResponses.DingTalkTokenError(check);

        if (!http.Request.HasFormContentType)
            return PlatformResponses.DingTalkError(400, "multipart/form-data is required");

        var form = await http.Request.ReadFormAsync();
        var file = form.Files["media"] ?? form.Files["file"] ?? form.Files.FirstOrDefault();
        if (file is null)
            return PlatformResponses.DingTalkError(400, "media file is required");

        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);

        var mediaId = mediaStore.Save(buffer.ToArray(), file.FileName);

        return PlatformResponses.DingTalkOk(new Dictionary<string, object?>
        {
            ["media_id"] = mediaId,
            ["type"] = http.Request.Query["type"].FirstOrDefault() ?? "image",
            ["created_at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
    }

    // =====================================================================
    // 钉钉待办（新版 API）
    // =====================================================================

    private static async Task<IResult> CreateTodo(
        HttpContext http, string unionId, TokenService tokens, MessageStore messages)
    {
        var auth = CheckOpenApiAuth(http, tokens);
        if (auth is not null) return auth;

        var request = await ParsedRequest.ReadAsync(http.Request);
        var body = request.Json as JsonObject ?? new JsonObject();
        var taskId = "todo_" + Guid.NewGuid().ToString("N")[..20];
        var normalized = MessageNormalizer.DingTalkTodo(body);

        var record = messages.Add(r =>
        {
            r.Platform = Platform;
            r.Api = "todo.v1.create";
            r.AppId = tokens.GetAppId(ReadOpenApiToken(http));
            r.Recipients = JoinNode(body["executorIds"]);
            r.Kind = "todo";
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
            ["id"] = taskId,
            ["subject"] = normalized.Title,
            ["description"] = normalized.Summary,
            ["creatorId"] = Str(body, "creatorId"),
            ["executorIds"] = body["executorIds"]?.DeepClone() ?? new JsonArray(),
            ["participantIds"] = body["participantIds"]?.DeepClone() ?? new JsonArray(),
            ["done"] = false,
            ["sourceId"] = Str(body, "sourceId"),
            ["dueTime"] = body["dueTime"]?.GetValue<long?>() ?? 0,
            ["priority"] = body["priority"]?.GetValue<int?>() ?? 20,
            ["detailUrl"] = body["detailUrl"]?.DeepClone() ?? new JsonObject()
        };

        messages.Update(record.Id, r => r.Response = JsonSerializer.Serialize(response, JsonDefaults.Pretty));
        return Results.Json(response, JsonDefaults.Web);
    }

    private static async Task<IResult> UpdateTodo(
        HttpContext http, string unionId, string taskId, TokenService tokens, MessageStore messages)
    {
        var auth = CheckOpenApiAuth(http, tokens);
        if (auth is not null) return auth;

        var request = await ParsedRequest.ReadAsync(http.Request);
        var body = request.Json as JsonObject ?? new JsonObject();
        var subject = Str(body, "subject");
        var description = Str(body, "description");
        var done = body["done"]?.GetValue<bool?>() ?? false;

        messages.UpdateByTaskId(Platform, taskId, r =>
        {
            if (!string.IsNullOrWhiteSpace(subject)) r.Title = subject;
            if (!string.IsNullOrWhiteSpace(description)) r.Summary = MessageNormalizer.Shorten(description);
            if (done) r.Status = "completed";
            r.Kind = "todo";

            // 把更新字段合并回原始 payload，预览里显示的是最新内容
            try
            {
                var original = JsonNode.Parse(r.Payload) as JsonObject ?? new JsonObject();
                foreach (var pair in body) original[pair.Key] = pair.Value?.DeepClone();
                r.Payload = original.ToJsonString(JsonDefaults.Pretty);
            }
            catch
            {
                // 忽略合并失败，保留旧 payload
            }
        });

        return Results.Json(new Dictionary<string, object?>
        {
            ["id"] = taskId,
            ["subject"] = subject,
            ["description"] = description,
            ["done"] = done
        }, JsonDefaults.Web);
    }

    private static IResult DeleteTodo(
        HttpContext http, string unionId, string taskId, TokenService tokens, MessageStore messages)
    {
        var auth = CheckOpenApiAuth(http, tokens);
        if (auth is not null) return auth;

        messages.UpdateByTaskId(Platform, taskId, r => r.Status = "deleted");
        return Results.Json(new Dictionary<string, object?>(), JsonDefaults.Web);
    }

    private static IResult JsapiTicket(
        HttpContext http, TokenService tokens)
    {
        var auth = CheckOpenApiAuth(http, tokens);
        if (auth is not null) return auth;

        return Results.Json(new Dictionary<string, object?>
        {
            ["jsapiTicket"] = "mock-ticket-" + Guid.NewGuid().ToString("N")[..16],
            ["expireIn"] = 7200
        }, JsonDefaults.Web);
    }

    // =====================================================================
    // 辅助
    // =====================================================================

    private static IResult? CheckOapiAuth(TokenService tokens, ParsedRequest request)
    {
        var check = tokens.Verify(Platform, request.Get("access_token"));
        return check.Ok ? null : PlatformResponses.DingTalkTokenError(check);
    }

    private static IResult? CheckOpenApiAuth(HttpContext http, TokenService tokens)
    {
        var check = tokens.Verify(Platform, ReadOpenApiToken(http) ?? http.Request.Query["access_token"].FirstOrDefault());
        return check.Ok ? null : PlatformResponses.DingTalkOpenApiAuthError(check);
    }

    private static string? ReadOpenApiToken(HttpContext http)
    {
        var header = http.Request.Headers["x-acs-dingtalk-access-token"].ToString();
        return string.IsNullOrWhiteSpace(header) ? null : header.Trim();
    }

    private static string StableId(string prefix, string input)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return prefix + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    private static string Tail(string value, int length) =>
        value.Length <= length ? value : value[^length..];

    private static string JoinNode(JsonNode? node)
    {
        if (node is JsonArray array)
            return string.Join(", ", array.Select(x => ParsedRequest.NodeToString(x) ?? "").Where(x => x.Length > 0));

        return ParsedRequest.NodeToString(node) ?? "";
    }

    private static string? Str(JsonNode? node, string name)
    {
        if (node is JsonObject obj)
        {
            foreach (var pair in obj)
            {
                if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
                    return ParsedRequest.NodeToString(pair.Value);
            }
        }

        return null;
    }

    private static string PrettyJson(string json)
    {
        try
        {
            var node = JsonNode.Parse(json);
            return node?.ToJsonString(JsonDefaults.Pretty) ?? json;
        }
        catch
        {
            return json;
        }
    }
}