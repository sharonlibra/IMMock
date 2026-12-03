using System.Text.Json;
using IMMock.Infrastructure;

namespace IMMock.App;

/// <summary>单个平台的配置。</summary>
public sealed class PlatformSettings
{
    /// <summary>新签发 token 的有效期（秒），默认 7200，与官方一致。</summary>
    public int TokenTtlSeconds { get; set; } = 7200;

    /// <summary>是否严格校验 access_token（过期 / 吊销 / 非本服务签发都拒绝）。</summary>
    public bool StrictTokenValidation { get; set; } = true;

    /// <summary>界面上模拟消息时展示的应用名称。</summary>
    public string AppName { get; set; } = "AskForm";
}

public sealed class MockSettings
{
    /// <summary>平台配置，key 为 feishu / dingtalk / wecom。</summary>
    public Dictionary<string, PlatformSettings> Platforms { get; set; } = DefaultPlatforms();

    /// <summary>内存中最多保留的消息条数。</summary>
    public int MaxMessages { get; set; } = 5000;

    /// <summary>是否把消息写入 data/messages.jsonl，重启后仍可查看。</summary>
    public bool PersistMessages { get; set; } = true;

    /// <summary>平台接口随机失败比例（0~1），0 表示关闭。</summary>
    public double FailureRate { get; set; }

    /// <summary>平台接口额外模拟延迟的最小值（毫秒）。</summary>
    public int MinLatencyMs { get; set; }

    /// <summary>平台接口额外模拟延迟的最大值（毫秒）。</summary>
    public int MaxLatencyMs { get; set; }

    public static Dictionary<string, PlatformSettings> DefaultPlatforms() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["feishu"] = new(),
        ["dingtalk"] = new(),
        ["wecom"] = new()
    };

    public MockSettings Clone() =>
        JsonSerializer.Deserialize<MockSettings>(JsonSerializer.Serialize(this, JsonDefaults.Web), JsonDefaults.Web)!;

    public PlatformSettings Platform(string platform) => Platforms[platform];

    public static MockSettings Sanitize(MockSettings input)
    {
        var result = input.Clone();

        result.Platforms ??= DefaultPlatforms();
        result.Platforms = new Dictionary<string, PlatformSettings>(result.Platforms, StringComparer.OrdinalIgnoreCase);

        foreach (var key in new[] { "feishu", "dingtalk", "wecom" })
        {
            if (!result.Platforms.TryGetValue(key, out var platform) || platform is null)
            {
                platform = new PlatformSettings();
                result.Platforms[key] = platform;
            }

            platform.TokenTtlSeconds = Math.Clamp(platform.TokenTtlSeconds, 5, 604800);
            platform.AppName = string.IsNullOrWhiteSpace(platform.AppName) ? "AskForm" : platform.AppName.Trim();
        }

        result.MaxMessages = Math.Clamp(result.MaxMessages, 100, 1_000_000);
        result.FailureRate = Math.Clamp(result.FailureRate, 0, 1);
        result.MinLatencyMs = Math.Clamp(result.MinLatencyMs, 0, 60_000);
        result.MaxLatencyMs = Math.Clamp(result.MaxLatencyMs, result.MinLatencyMs, 60_000);

        return result;
    }
}

/// <summary>配置的加载 / 持久化 / 热更新。</summary>
public sealed class MockSettingsStore
{
    private readonly string _path;
    private readonly object _sync = new();
    private MockSettings _current;

    public MockSettingsStore(IHostEnvironment env)
    {
        DataDir = ResolveDataDir(env);
        Directory.CreateDirectory(DataDir);
        _path = Path.Combine(DataDir, "settings.json");
        _current = Load();
    }

    public string DataDir { get; }

    public MockSettings Current => Volatile.Read(ref _current);

    public event Action? Changed;

    public MockSettings Snapshot() => Current.Clone();

    public MockSettings Update(MockSettings incoming)
    {
        var sanitized = MockSettings.Sanitize(incoming);
        lock (_sync)
        {
            _current = sanitized;
            WriteAtomic(_path, JsonSerializer.Serialize(sanitized, JsonDefaults.Pretty));
        }

        Changed?.Invoke();
        return sanitized.Clone();
    }

    private MockSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var json = File.ReadAllText(_path);
                var loaded = JsonSerializer.Deserialize<MockSettings>(json, JsonDefaults.Web);
                if (loaded is not null) return MockSettings.Sanitize(loaded);
            }
        }
        catch
        {
            // 配置文件损坏时回退到默认值，不阻止服务启动
        }

        return MockSettings.Sanitize(new MockSettings());
    }

    public static string ResolveDataDir(IHostEnvironment env)
    {
        var configured = Environment.GetEnvironmentVariable("IMMOCK_DATA_DIR");
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(env.ContentRootPath, "data")
            : Path.GetFullPath(configured);
    }

    public static void WriteAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var temp = path + ".tmp";
        File.WriteAllText(temp, content);
        File.Move(temp, path, overwrite: true);
    }
}