using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IMMock.Infrastructure;

namespace IMMock.App;

public sealed class NormalizedMessage
{
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? Url { get; set; }
    public string? ButtonText { get; set; }
    public string? MediaId { get; set; }
}

/// <summary>
/// 从各平台的原始消息体中提取列表页需要的标题 / 摘要 / 链接。
/// 真正的消息渲染由前端按平台原始 JSON 还原，这里只做展示摘要。
/// </summary>
public static class MessageNormalizer
{
    private static readonly Regex MarkdownLink = new(@"\[([^\]]*)\]\(([^)]*)\)", RegexOptions.Compiled);
    private static readonly Regex HtmlTag = new("<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex MultiWhitespace = new(@"\s+", RegexOptions.Compiled);

    public static NormalizedMessage Feishu(string msgType, string? contentJson)
    {
        var result = new NormalizedMessage { Kind = string.IsNullOrWhiteSpace(msgType) ? "text" : msgType };
        var node = TryParse(contentJson);

        switch (result.Kind)
        {
            case "text":
                result.Title = "文本消息";
                result.Summary = Shorten(Str(node, "text"));
                break;

            case "post":
            {
                var post = node?["zh_cn"] ?? node;
                result.Title = Shorten(Str(post, "title"));
                if (string.IsNullOrWhiteSpace(result.Title)) result.Title = "富文本消息";
                result.Summary = Shorten(StripMarkdown(FlattenPost(post)));
                break;
            }

            case "interactive":
            {
                var headerTitle = node?["header"]?["title"];
                result.Title = Shorten(Str(headerTitle, "content"));
                if (string.IsNullOrWhiteSpace(result.Title)) result.Title = "消息卡片";

                var elements = node?["body"]?["elements"] as JsonArray;
                var texts = new List<string>();
                if (elements is not null)
                {
                    foreach (var element in elements)
                    {
                        var tag = Str(element, "tag");
                        if (tag is "markdown" or "markdown_v2" or "div") texts.Add(Str(element, "content") ?? "");
                        if (tag == "button")
                        {
                            result.ButtonText ??= Str(element?["text"], "content");
                            result.Url ??= Str(element?["behaviors"]?[0], "default_url")
                                            ?? Str(element?["behaviors"]?[0], "url");
                        }
                    }
                }

                result.Summary = Shorten(StripMarkdown(string.Join("\n", texts)));
                break;
            }

            case "image":
                result.Title = "图片消息";
                result.Summary = "image_key: " + (Str(node, "image_key") ?? "");
                break;

            default:
                result.Title = result.Kind;
                result.Summary = Shorten(contentJson);
                break;
        }

        result.Summary = Shorten(result.Summary);
        return result;
    }

    public static NormalizedMessage DingTalk(string? msgJson)
    {
        var result = new NormalizedMessage();
        var node = TryParse(msgJson);
        var msgType = Str(node, "msgtype")?.ToLowerInvariant() ?? "text";
        result.Kind = msgType == "oa" ? "oa" : msgType;

        switch (msgType)
        {
            case "text":
                result.Title = "文本消息";
                result.Summary = Shorten(Str(node?["text"], "content"));
                break;

            case "markdown":
                result.Title = Shorten(Str(node?["markdown"], "title"));
                if (string.IsNullOrWhiteSpace(result.Title)) result.Title = "Markdown 消息";
                result.Summary = Shorten(StripMarkdown(Str(node?["markdown"], "text")));
                break;

            case "action_card":
            {
                var card = node?["action_card"];
                result.Title = Shorten(Str(card, "title") ?? Str(card, "single_title") ?? "卡片消息");
                result.Summary = Shorten(StripMarkdown(Str(card, "markdown")));
                result.ButtonText = Str(card, "single_title");
                result.Url = Str(card, "single_url");
                break;
            }

            case "oa":
            {
                var oa = node?["oa"];
                result.Title = Shorten(Str(oa?["body"], "title") ?? Str(oa?["head"], "text") ?? "OA 消息");
                result.Summary = Shorten(StripMarkdown(Str(oa?["body"], "content")));
                result.Url = Str(oa, "message_url") ?? Str(oa, "pc_message_url");
                break;
            }

            case "image":
                result.Title = "图片消息";
                result.MediaId = Str(node?["image"], "media_id");
                result.Summary = "media_id: " + (result.MediaId ?? "");
                break;

            case "link":
            {
                var link = node?["link"];
                result.Title = Shorten(Str(link, "title") ?? "链接消息");
                result.Summary = Shorten(Str(link, "text"));
                result.Url = Str(link, "message_url");
                break;
            }

            default:
                result.Title = msgType;
                result.Summary = Shorten(msgJson);
                break;
        }

        result.Summary = Shorten(result.Summary);
        return result;
    }

    public static NormalizedMessage DingTalkTodo(JsonNode? body)
    {
        return new NormalizedMessage
        {
            Kind = "todo",
            Title = Shorten(Str(body, "subject") ?? "钉钉待办"),
            Summary = Shorten(StripMarkdown(Str(body, "description"))),
            Url = Str(body?["detailUrl"], "pcUrl") ?? Str(body?["detailUrl"], "appUrl")
        };
    }

    public static NormalizedMessage WeCom(JsonNode? body)
    {
        var result = new NormalizedMessage();
        var msgType = Str(body, "msgtype")?.ToLowerInvariant() ?? "text";
        result.Kind = msgType;

        switch (msgType)
        {
            case "text":
                result.Title = "文本消息";
                result.Summary = Shorten(Str(body?["text"], "content"));
                break;

            case "textcard":
            {
                var card = body?["textcard"];
                result.Title = Shorten(Str(card, "title") ?? "文本卡片消息");
                result.Summary = Shorten(StripMarkdown(Str(card, "description")));
                result.Url = Str(card, "url");
                result.ButtonText = Str(card, "btntxt");
                break;
            }

            case "markdown":
            {
                var markdownText = Str(body?["markdown"], "content");
                var firstLine = Shorten(StripMarkdown(FirstLine(markdownText)));
                result.Title = string.IsNullOrWhiteSpace(firstLine) ? "Markdown 消息" : firstLine;
                result.Summary = Shorten(StripMarkdown(markdownText));
                break;
            }

            case "news":
                result.Title = Shorten(Str(body?["news"]?["articles"]?[0], "title") ?? "图文消息");
                result.Summary = Shorten(Str(body?["news"]?["articles"]?[0], "description"));
                result.Url = Str(body?["news"]?["articles"]?[0], "url");
                break;

            case "image":
                result.Title = "图片消息";
                result.MediaId = Str(body?["image"], "media_id");
                result.Summary = "media_id: " + (result.MediaId ?? "");
                break;

            default:
                result.Title = msgType;
                result.Summary = Shorten(body?.ToJsonString());
                break;
        }

        result.Summary = Shorten(result.Summary);
        return result;
    }

    public static NormalizedMessage FeishuTask(JsonNode? body)
    {
        var task = body?["task"] ?? body;
        return new NormalizedMessage
        {
            Kind = "task",
            Title = Shorten(Str(task, "summary") ?? Str(task, "rich_summary") ?? "飞书任务"),
            Summary = Shorten(StripMarkdown(Str(task, "description") ?? Str(task, "rich_description"))),
            Url = Str(task?["origin"]?["href"], "url")
        };
    }

    public static string Shorten(string? text, int max = 220)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var normalized = MultiWhitespace.Replace(text, " ").Trim();
        return normalized.Length <= max ? normalized : normalized[..(max - 1)] + "…";
    }

    public static string StripMarkdown(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var value = MarkdownLink.Replace(text, "$1");
        value = HtmlTag.Replace(value, " ");
        value = value.Replace("**", "").Replace("__", "").Replace("`", "");
        value = Regex.Replace(value, @"^[#>\-\*\+\s]+", "", RegexOptions.Multiline);
        return value.Trim();
    }

    private static string? FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var line = text.Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
        return Shorten(line);
    }

    private static string FlattenPost(JsonNode? post)
    {
        if (post is null) return "";

        var builder = new System.Text.StringBuilder();

        if (post["content"] is JsonArray rows)
        {
            foreach (var row in rows)
            {
                if (row is not JsonArray cells) continue;
                foreach (var cell in cells)
                {
                    var tag = Str(cell, "tag");
                    if (tag is "md" or "text") builder.AppendLine(Str(cell, "text"));
                    else if (tag == "a") builder.AppendLine(Str(cell, "text") ?? Str(cell, "href"));
                }
            }
        }

        return builder.ToString();
    }

    private static JsonNode? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try { return JsonNode.Parse(json); }
        catch
        {
            // 有些调用方直接把纯文本放在 content 里
            return JsonValue.Create(json);
        }
    }

    private static string? Str(JsonNode? node, string name)
    {
        if (node is JsonObject obj)
        {
            foreach (var pair in obj)
            {
                if (!string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) continue;
                return ParsedRequest.NodeToString(pair.Value);
            }
        }

        return null;
    }
}