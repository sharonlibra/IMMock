using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IMMock.Infrastructure;

/// <summary>
/// 统一的请求读取：同时兼容 JSON、application/x-www-form-urlencoded。
/// 钉钉老的 TOP SDK 用表单提交，新 SDK 和飞书/企微用 JSON。
/// </summary>
public sealed class ParsedRequest
{
    private const int MaxBodyBytes = 4 * 1024 * 1024;

    public string Method { get; private init; } = "";
    public string Path { get; private init; } = "";
    public string Query { get; private init; } = "";
    public string ContentType { get; private init; } = "";
    public string BodyText { get; private init; } = "";
    public JsonNode? Json { get; private init; }
    public Dictionary<string, string> Form { get; private init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> QueryValues { get; private init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Headers { get; private init; } = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<ParsedRequest> ReadAsync(HttpRequest request)
    {
        string body;
        using (var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true))
        {
            body = await reader.ReadToEndAsync();
        }

        if (body.Length > MaxBodyBytes) body = body[..MaxBodyBytes];

        var contentType = request.ContentType ?? "";
        JsonNode? json = null;
        var form = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (LooksLikeJson(body))
        {
            try { json = JsonNode.Parse(body); }
            catch { /* fall through */ }
        }

        if (json is null && (contentType.Contains("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) || body.Contains('=')))
        {
            form = ParseForm(body);
        }

        var headers = request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        var queryValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in request.Query) queryValues[pair.Key] = pair.Value.ToString();

        return new ParsedRequest
        {
            Method = request.Method,
            Path = request.Path.Value ?? "",
            Query = request.QueryString.Value ?? "",
            ContentType = contentType,
            BodyText = body,
            Json = json,
            Form = form,
            QueryValues = queryValues,
            Headers = headers
        };
    }

    /// <summary>兼容 JSON / 表单两种传参，key 不区分大小写。</summary>
    public string? Get(string name)
    {
        if (Form.TryGetValue(name, out var formValue)) return formValue;

        if (Json is JsonObject obj)
        {
            foreach (var pair in obj)
            {
                if (!string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) continue;
                return NodeToString(pair.Value);
            }
        }

        return QueryValues.TryGetValue(name, out var queryValue) ? queryValue : null;
    }

    public JsonNode? GetNode(string name)
    {
        if (Json is JsonObject obj)
        {
            foreach (var pair in obj)
            {
                if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) return pair.Value;
            }
        }

        var text = Get(name);
        if (text is null) return null;

        try { return JsonNode.Parse(text); }
        catch { return JsonValue.Create(text); }
    }

    public string RawRequestJson()
    {
        var safeHeaders = Headers
            .Where(h => !h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(h => h.Key, h => h.Value);

        var raw = new Dictionary<string, object?>
        {
            ["method"] = Method,
            ["path"] = Path,
            ["query"] = Query,
            ["contentType"] = ContentType,
            ["headers"] = safeHeaders,
            ["body"] = BodyText.Length > 64 * 1024 ? BodyText[..(64 * 1024)] : BodyText
        };

        return JsonSerializer.Serialize(raw, JsonDefaults.Pretty);
    }

    public static string? NodeToString(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue value)
        {
            try { return value.TryGetValue<string>(out var text) ? text : value.ToJsonString(); }
            catch { return value.ToJsonString(); }
        }

        return node.ToJsonString();
    }

    private static bool LooksLikeJson(string body)
    {
        foreach (var c in body)
        {
            if (char.IsWhiteSpace(c)) continue;
            return c == '{' || c == '[';
        }

        return false;
    }

    private static Dictionary<string, string> ParseForm(string body)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pair in body.Split('&'))
        {
            if (pair.Length == 0) continue;

            var index = pair.IndexOf('=');
            var key = index < 0 ? pair : pair[..index];
            var value = index < 0 ? "" : pair[(index + 1)..];

            key = Decode(key);
            value = Decode(value);
            result[key] = value;
        }

        return result;
    }

    private static string Decode(string input)
    {
        try { return Uri.UnescapeDataString(input.Replace('+', ' ')); }
        catch { return input; }
    }
}