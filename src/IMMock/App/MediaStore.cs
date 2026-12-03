using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace IMMock.App;

/// <summary>
/// 保存钉钉 media/upload 上传的图片，供界面预览。
/// 同时写入 data/media，服务重启后图片仍然可见。
/// </summary>
public sealed class MediaStore
{
    private static readonly Regex IdPattern = new("^mockmedia_[a-f0-9]+$", RegexOptions.Compiled);

    private readonly string _directory;
    private readonly ConcurrentDictionary<string, MediaItem> _cache = new(StringComparer.OrdinalIgnoreCase);

    public MediaStore(MockSettingsStore settings)
    {
        _directory = Path.Combine(settings.DataDir, "media");
        Directory.CreateDirectory(_directory);
    }

    public string Save(byte[] content, string? fileName)
    {
        var id = "mockmedia_" + Guid.NewGuid().ToString("N");
        var contentType = GuessContentType(fileName, content);
        var item = new MediaItem(content, contentType);

        _cache[id] = item;

        try
        {
            File.WriteAllBytes(Path.Combine(_directory, id + ExtensionFor(contentType)), content);
        }
        catch
        {
            // 磁盘写入失败时仍可从内存预览
        }

        return id;
    }

    public MediaItem? Get(string id)
    {
        if (_cache.TryGetValue(id, out var cached)) return cached;
        if (!IdPattern.IsMatch(id)) return null;

        try
        {
            foreach (var file in Directory.EnumerateFiles(_directory, id + ".*"))
            {
                var content = File.ReadAllBytes(file);
                var contentType = ContentTypeForExtension(Path.GetExtension(file));
                var item = new MediaItem(content, contentType);
                _cache[id] = item;
                return item;
            }
        }
        catch
        {
            // 文件读取失败按不存在处理
        }

        return null;
    }

    private static string ExtensionFor(string contentType) => contentType switch
    {
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        "image/gif" => ".gif",
        "image/webp" => ".webp",
        "image/bmp" => ".bmp",
        _ => ".bin"
    };

    private static string ContentTypeForExtension(string extension) => extension.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        _ => "application/octet-stream"
    };

    private static string GuessContentType(string? fileName, byte[] content)
    {
        var extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        switch (extension)
        {
            case ".jpg":
            case ".jpeg": return "image/jpeg";
            case ".png": return "image/png";
            case ".gif": return "image/gif";
            case ".webp": return "image/webp";
            case ".bmp": return "image/bmp";
        }

        if (content.Length >= 4)
        {
            if (content[0] == 0x89 && content[1] == 0x50 && content[2] == 0x4E && content[3] == 0x47) return "image/png";
            if (content[0] == 0xFF && content[1] == 0xD8) return "image/jpeg";
            if (content[0] == 0x47 && content[1] == 0x49 && content[2] == 0x46) return "image/gif";
        }

        return "application/octet-stream";
    }
}

public sealed class MediaItem
{
    public MediaItem(byte[] content, string contentType)
    {
        Content = content;
        ContentType = contentType;
    }

    public byte[] Content { get; }
    public string ContentType { get; }
}