using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IMMock.App;
using IMMock.Infrastructure;

namespace IMMock.Endpoints;

/// <summary>
/// 企业微信接口 Mock（qyapi.weixin.qq.com 的出站部分）。
/// </summary>
public static class WeComEndpoints
{
    private const string Platform = "wecom";

    public static IEndpointRouteBuilder MapWeComEndpoints(this IEndpointRouteBuilder app)
    {
        // 同时支持官方路径和 /wecom 前缀路径，避免与其他平台的接口名冲突
        MapWeComRoutes(app, string.Empty);
        MapWeComRoutes(app, "/wecom");
        return app;
    }

    private static void MapWeComRoutes(IEndpointRouteBuilder app, string prefix)
    {
        // ---------- 令牌 ----------
        app.MapGet(prefix + "/cgi-bin/gettoken", GetToken);
        app.MapPost(prefix + "/cgi-bin/gettoken", GetToken);
        app.MapPost(prefix + "/cgi-bin/service/get_corp_token", GetCorpToken);

        // ---------- 消息 ----------
        app.MapPost(prefix + "/cgi-bin/message/send", SendMessage);

        // ---------- 用户 ----------
        app.MapPost(prefix + "/cgi-bin/user/getuserid", GetUserIdByMobile);
        app.MapPost(prefix + "/cgi-bin/user/get_userid_by_email", GetUserIdByEmail);
        app.MapPost(prefix + "/cgi-bin/batch/userid_to_openuserid", ConvertUserIdToOpenUserId);
        app.MapGet(prefix + "/cgi-bin/user/list", GetDepartmentUsers);
        app.MapGet(prefix + "/cgi-bin/user/simplelist", GetDepartmentUsers);
        app.MapGet(prefix + "/cgi-bin/user/get", GetUser);
        app.MapGet(prefix + "/cgi-bin/department/list", GetDepartments);
    }

    private static async Task<IResult> GetToken(
        HttpContext http, TokenService tokens, RequestStats stats)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var corpId = request.Get("corpid") ?? request.Get("corp_id") ?? "";
        var secret = request.Get("corpsecret") ?? request.Get("corp_secret") ?? "";

        if (string.IsNullOrWhiteSpace(corpId))
            return PlatformResponses.WeComError(41002, "missing corpid");
        if (string.IsNullOrWhiteSpace(secret))
            return PlatformResponses.WeComError(41004, "missing corpsecret");

        var (token, expiresIn) = tokens.Issue(Platform, corpId);
        stats.TokensIssued();

        return PlatformResponses.WeComOk(new Dictionary<string, object?>
        {
            ["access_token"] = token,
            ["expires_in"] = expiresIn
        });
    }

    private static async Task<IResult> GetCorpToken(
        HttpContext http, TokenService tokens, RequestStats stats)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var corpId = request.Get("auth_corpid") ?? request.Get("corpid") ?? "";
        var (token, expiresIn) = tokens.Issue(Platform, corpId);
        stats.TokensIssued();

        return PlatformResponses.WeComOk(new Dictionary<string, object?>
        {
            ["access_token"] = token,
            ["expires_in"] = expiresIn
        });
    }

    private static async Task<IResult> SendMessage(
        HttpContext http, TokenService tokens, MessageStore messages)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var auth = CheckAuth(tokens, request);
        if (auth is not null) return auth;

        var body = request.Json as JsonObject ?? new JsonObject();
        var msgType = Str(body, "msgtype");
        if (string.IsNullOrWhiteSpace(msgType))
            return PlatformResponses.WeComError(40008, "msgtype is required");

        var normalized = MessageNormalizer.WeCom(body);
        var agentId = Str(body, "agentid") ?? "";
        var recipients = Str(body, "touser") ?? Str(body, "toparty") ?? Str(body, "totag") ?? "";

        var record = messages.Add(r =>
        {
            r.Platform = Platform;
            r.Api = "message.send";
            r.AppId = tokens.GetAppId(request.Get("access_token"));
            r.AgentId = agentId;
            r.Recipients = recipients.Replace("|", ", ");
            r.Kind = normalized.Kind;
            r.Title = normalized.Title;
            r.Summary = normalized.Summary;
            r.Payload = JsonSerializer.Serialize(body, JsonDefaults.Pretty);
            r.Url = normalized.Url;
            r.ButtonText = normalized.ButtonText;
            r.MediaId = normalized.MediaId;
            r.Request = request.RawRequestJson();
        });

        var response = new Dictionary<string, object?>
        {
            ["errcode"] = 0,
            ["errmsg"] = "ok",
            ["invaliduser"] = "",
            ["invalidparty"] = "",
            ["invalidtag"] = "",
            ["unlicenseduser"] = "",
            ["msgid"] = "mock_" + Guid.NewGuid().ToString("N")[..20]
        };

        messages.Update(record.Id, r => r.Response = JsonSerializer.Serialize(response, JsonDefaults.Pretty));
        return Results.Json(response, JsonDefaults.Web);
    }

    private static async Task<IResult> GetUserIdByMobile(
        HttpContext http, TokenService tokens)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var auth = CheckAuth(tokens, request);
        if (auth is not null) return auth;

        var mobile = request.Get("mobile");
        if (string.IsNullOrWhiteSpace(mobile))
            return PlatformResponses.WeComError(40003, "mobile is required");

        return PlatformResponses.WeComOk(new Dictionary<string, object?>
        {
            ["userid"] = StableId("u_", mobile)
        });
    }

    private static async Task<IResult> GetUserIdByEmail(
        HttpContext http, TokenService tokens)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var auth = CheckAuth(tokens, request);
        if (auth is not null) return auth;

        var email = request.Get("email");
        if (string.IsNullOrWhiteSpace(email))
            return PlatformResponses.WeComError(40003, "email is required");

        return PlatformResponses.WeComOk(new Dictionary<string, object?>
        {
            ["userid"] = StableId("u_", email)
        });
    }

    private static async Task<IResult> ConvertUserIdToOpenUserId(
        HttpContext http, TokenService tokens)
    {
        var request = await ParsedRequest.ReadAsync(http.Request);
        var auth = CheckAuth(tokens, request);
        if (auth is not null) return auth;

        JsonNode? userIdsNode = request.GetNode("userid_list");
        if (userIdsNode is null)
        {
            var raw = request.Get("userid_list");
            if (!string.IsNullOrWhiteSpace(raw)) userIdsNode = JsonValue.Create(raw);
        }

        var ids = ReadUserIdList(userIdsNode);
        if (ids.Count == 0)
            return PlatformResponses.WeComError(40003, "userid_list is required");

        var openUsers = ids.Select(id => new Dictionary<string, object?>
        {
            ["userid"] = id,
            ["open_userid"] = StableId("o_", id)
        }).ToArray();

        return PlatformResponses.WeComOk(new Dictionary<string, object?>
        {
            ["open_userid_list"] = openUsers,
            ["invalid_userid_list"] = Array.Empty<string>()
        });
    }

    private static IResult GetDepartmentUsers(
        HttpContext http, TokenService tokens)
    {
        var auth = CheckAuth(tokens, http.Request.Query["access_token"].FirstOrDefault());
        if (auth is not null) return auth;

        var departmentId = http.Request.Query["department_id"].FirstOrDefault() ?? "1";
        var user = DemoUser(departmentId);

        return PlatformResponses.WeComOk(new Dictionary<string, object?>
        {
            ["userlist"] = new[] { user }
        });
    }

    private static IResult GetUser(
        HttpContext http, TokenService tokens)
    {
        var auth = CheckAuth(tokens, http.Request.Query["access_token"].FirstOrDefault());
        if (auth is not null) return auth;

        var userId = http.Request.Query["userid"].FirstOrDefault() ?? "mock_user";
        return PlatformResponses.WeComOk(DemoUser("1", userId));
    }

    private static IResult GetDepartments(
        HttpContext http, TokenService tokens)
    {
        var auth = CheckAuth(tokens, http.Request.Query["access_token"].FirstOrDefault());
        if (auth is not null) return auth;

        return PlatformResponses.WeComOk(new Dictionary<string, object?>
        {
            ["department"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["id"] = 1,
                    ["name"] = "Mock Corp",
                    ["parentid"] = 0,
                    ["order"] = 1
                }
            }
        });
    }

    // =====================================================================
    // 辅助
    // =====================================================================

    private static IResult? CheckAuth(TokenService tokens, ParsedRequest request) =>
        CheckAuth(tokens, request.Get("access_token"));

    private static IResult? CheckAuth(TokenService tokens, string? token)
    {
        var check = tokens.Verify(Platform, token);
        return check.Ok ? null : PlatformResponses.WeComTokenError(check);
    }

    private static List<string> ReadUserIdList(JsonNode? node)
    {
        var list = new List<string>();

        if (node is JsonArray array)
        {
            foreach (var item in array)
            {
                var value = ParsedRequest.NodeToString(item);
                if (!string.IsNullOrWhiteSpace(value)) list.Add(value);
            }
        }
        else
        {
            var value = ParsedRequest.NodeToString(node);
            if (!string.IsNullOrWhiteSpace(value))
                list.AddRange(value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        return list;
    }

    private static Dictionary<string, object?> DemoUser(string departmentId, string userId = "mock_user")
    {
        return new Dictionary<string, object?>
        {
            ["userid"] = userId,
            ["name"] = "Mock User",
            ["department"] = new[] { int.TryParse(departmentId, out var id) ? id : 1 },
            ["order"] = new[] { 0 },
            ["position"] = "",
            ["mobile"] = "13800000000",
            ["gender"] = "1",
            ["email"] = "mock.user@example.com",
            ["biz_mail"] = "",
            ["is_leader_in_dept"] = new[] { 0 },
            ["direct_leader"] = Array.Empty<string>(),
            ["avatar"] = "",
            ["thumb_avatar"] = "",
            ["telephone"] = "",
            ["alias"] = "",
            ["status"] = 1,
            ["address"] = "",
            ["english_name"] = "Mock User",
            ["open_userid"] = StableId("o_", userId),
            ["main_department"] = 1,
            ["qr_code"] = ""
        };
    }

    private static string StableId(string prefix, string input)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return prefix + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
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
}