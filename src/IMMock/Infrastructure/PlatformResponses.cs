using IMMock.App;

namespace IMMock.Infrastructure;

/// <summary>各平台响应体封装，字段名与官方接口保持一致。</summary>
public static class PlatformResponses
{
    public static IResult FeishuOk(object? data = null) =>
        Results.Json(new Dictionary<string, object?>
        {
            ["code"] = 0,
            ["msg"] = "ok",
            ["data"] = data
        }, JsonDefaults.Web);

    public static IResult FeishuOkRaw(Dictionary<string, object?> body) =>
        Results.Json(body, JsonDefaults.Web);

    public static IResult FeishuError(int code, string message) =>
        Results.Json(new Dictionary<string, object?>
        {
            ["code"] = code,
            ["msg"] = message
        }, JsonDefaults.Web);

    public static IResult FeishuTokenError(TokenCheck check) => check.Status switch
    {
        TokenCheckStatus.Missing => FeishuError(99991661, "Missing access token for authorization."),
        TokenCheckStatus.Expired => FeishuError(99991677, "The access token has expired."),
        _ => FeishuError(99991663, "Invalid access token for authorization.")
    };

    public static IResult DingTalkOk(object? extra = null, string message = "ok")
    {
        var body = new Dictionary<string, object?>
        {
            ["errcode"] = 0,
            ["errmsg"] = message
        };

        if (extra is not null)
        {
            foreach (var pair in ToDictionary(extra)) body[pair.Key] = pair.Value;
        }

        return Results.Json(body, JsonDefaults.Web);
    }

    public static IResult DingTalkError(int code, string message, object? extra = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["errcode"] = code,
            ["errmsg"] = message
        };

        if (extra is not null)
        {
            foreach (var pair in ToDictionary(extra)) body[pair.Key] = pair.Value;
        }

        return Results.Json(body, JsonDefaults.Web);
    }

    public static IResult DingTalkTokenError(TokenCheck check)
    {
        // 钉钉统一返回 40014 表示 access_token 不合法，客户端只认 errcode。
        _ = check;
        return DingTalkError(40014, "不合法的access_token");
    }

    /// <summary>钉钉新版 openapi（api.dingtalk.com）用 HTTP 状态码表示鉴权失败。</summary>
    public static IResult DingTalkOpenApiAuthError(TokenCheck check)
    {
        _ = check;
        return Results.Json(new Dictionary<string, object?>
        {
            ["code"] = "InvalidAuthentication",
            ["message"] = "Invalid access token",
            ["requestid"] = Guid.NewGuid().ToString("N")
        }, JsonDefaults.Web, statusCode: StatusCodes.Status401Unauthorized);
    }

    public static IResult WeComOk(object? extra = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["errcode"] = 0,
            ["errmsg"] = "ok"
        };

        if (extra is not null)
        {
            foreach (var pair in ToDictionary(extra)) body[pair.Key] = pair.Value;
        }

        return Results.Json(body, JsonDefaults.Web);
    }

    public static IResult WeComError(int code, string message) =>
        Results.Json(new Dictionary<string, object?>
        {
            ["errcode"] = code,
            ["errmsg"] = message
        }, JsonDefaults.Web);

    public static IResult WeComTokenError(TokenCheck check) => check.Status switch
    {
        TokenCheckStatus.Missing => WeComError(41001, "missing access_token"),
        TokenCheckStatus.Expired => WeComError(42001, "access_token expired"),
        _ => WeComError(40014, "invalid access_token")
    };

    private static Dictionary<string, object?> ToDictionary(object extra)
    {
        if (extra is Dictionary<string, object?> dictionary) return dictionary;

        var json = System.Text.Json.JsonSerializer.Serialize(extra, JsonDefaults.Web);
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object?>>(json, JsonDefaults.Web)
               ?? new Dictionary<string, object?>();
    }
}