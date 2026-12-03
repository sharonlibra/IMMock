using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using IMMock.Infrastructure;

namespace IMMock.App;

public enum TokenCheckStatus
{
    Ok,
    Missing,
    Invalid,
    Expired,
    Revoked
}

public sealed class TokenCheck
{
    public TokenCheckStatus Status { get; init; }

    public bool Ok => Status == TokenCheckStatus.Ok;

    public static readonly TokenCheck Success = new() { Status = TokenCheckStatus.Ok };
}

public sealed class IssuedToken
{
    public string Token { get; set; } = "";
    public string Platform { get; set; } = "";
    public string AppId { get; set; } = "";
    public DateTimeOffset IssuedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public bool Revoked { get; set; }

    [JsonIgnore]
    public int RemainingSeconds => Math.Max(0, (int)Math.Round((ExpiresAt - DateTimeOffset.UtcNow).TotalSeconds));
}

/// <summary>
/// 各平台的 access_token 签发与校验。
///
/// token 自身携带签发时间与过期时间（与平台返回的令牌一样是不透明字符串），
/// 因此服务重启后仍然可以继续校验，不会把调用方缓存的 token 全部判成非法。
/// </summary>
public sealed class TokenService
{
    private const int MaxIssuedTokens = 2000;

    private readonly MockSettingsStore _settings;
    private readonly string _statePath;
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<string, IssuedToken> _issued = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _revoked = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _invalidatedBefore = new(StringComparer.OrdinalIgnoreCase);

    public TokenService(MockSettingsStore settings)
    {
        _settings = settings;
        _statePath = Path.Combine(settings.DataDir, "tokens.json");
        Load();
    }

    public static string PlatformPrefix(string platform) => platform switch
    {
        "feishu" => "t-",
        "dingtalk" => "dt-",
        "wecom" => "wc-",
        _ => "t-"
    };

    public (string Token, int ExpiresIn) Issue(string platform, string appId)
    {
        var platformSettings = _settings.Current.Platform(platform);
        var ttl = platformSettings.TokenTtlSeconds;

        var issuedAt = DateTimeOffset.UtcNow;
        var expiresAt = issuedAt.AddSeconds(ttl);
        var token = PlatformPrefix(platform)
                    + issuedAt.ToUnixTimeSeconds().ToString()
                    + "-"
                    + expiresAt.ToUnixTimeSeconds().ToString()
                    + "-"
                    + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

        var record = new IssuedToken
        {
            Token = token,
            Platform = platform,
            AppId = appId,
            IssuedAt = issuedAt,
            ExpiresAt = expiresAt
        };

        _issued[token] = record;
        Trim();
        Save();

        return (token, ttl);
    }

    public TokenCheck Verify(string platform, string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return new TokenCheck { Status = TokenCheckStatus.Missing };

        var platformSettings = _settings.Current.Platform(platform);
        if (!platformSettings.StrictTokenValidation) return TokenCheck.Success;

        if (_revoked.ContainsKey(token)) return new TokenCheck { Status = TokenCheckStatus.Revoked };

        if (!TryParse(token, platform, out var issuedUnix, out var expiresUnix))
            return new TokenCheck { Status = TokenCheckStatus.Invalid };

        // 只拒绝“过期动作之前”签发的令牌；同一秒内之后签发的令牌仍然有效。
        if (_invalidatedBefore.TryGetValue(platform, out var cutoff) && issuedUnix < cutoff)
            return new TokenCheck { Status = TokenCheckStatus.Revoked };

        if (expiresUnix <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            return new TokenCheck { Status = TokenCheckStatus.Expired };

        return TokenCheck.Success;
    }

    public string GetAppId(string? token) =>
        token is not null && _issued.TryGetValue(token, out var issued) ? issued.AppId : "";

    public IReadOnlyList<IssuedToken> Snapshot()
    {
        var list = _issued.Values
            .OrderByDescending(t => t.IssuedAt)
            .Select(t => new IssuedToken
            {
                Token = t.Token,
                Platform = t.Platform,
                AppId = t.AppId,
                IssuedAt = t.IssuedAt,
                ExpiresAt = t.ExpiresAt,
                Revoked = t.Revoked || _revoked.ContainsKey(t.Token)
            })
            .ToList();

        return list;
    }

    public int ExpireAll(string? platform)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var count = 0;

        if (string.IsNullOrWhiteSpace(platform))
        {
            foreach (var key in new[] { "feishu", "dingtalk", "wecom" })
            {
                _invalidatedBefore[key] = now;
                count += MarkRevoked(key);
            }
        }
        else
        {
            _invalidatedBefore[platform] = now;
            count += MarkRevoked(platform);
        }

        Save();
        return count;
    }

    public bool Revoke(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;

        _revoked[token] = 1;
        if (_issued.TryGetValue(token, out var issued)) issued.Revoked = true;
        Save();
        return true;
    }

    public int ActiveCount(string platform)
    {
        return _issued.Values.Count(t => t.Platform == platform
                                         && !t.Revoked
                                         && !_revoked.ContainsKey(t.Token)
                                         && t.ExpiresAt > DateTimeOffset.UtcNow);
    }

    private int MarkRevoked(string platform)
    {
        var count = 0;
        foreach (var item in _issued.Values.Where(t => t.Platform == platform))
        {
            item.Revoked = true;
            _revoked[item.Token] = 1;
            count++;
        }

        return count;
    }

    private void Trim()
    {
        if (_issued.Count <= MaxIssuedTokens) return;

        var remove = _issued.Values
            .OrderBy(t => t.ExpiresAt)
            .Take(_issued.Count - MaxIssuedTokens)
            .Select(t => t.Token)
            .ToList();

        foreach (var token in remove) _issued.TryRemove(token, out _);
    }

    private static bool TryParse(string token, string platform, out long issuedUnix, out long expiresUnix)
    {
        issuedUnix = 0;
        expiresUnix = 0;

        var prefix = PlatformPrefix(platform);
        if (!token.StartsWith(prefix, StringComparison.Ordinal)) return false;

        var rest = token[prefix.Length..];
        var parts = rest.Split('-');
        if (parts.Length < 3) return false;

        return long.TryParse(parts[0], out issuedUnix)
               && long.TryParse(parts[1], out expiresUnix)
               && expiresUnix > issuedUnix;
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_statePath)) return;

            var state = JsonSerializer.Deserialize<TokenState>(File.ReadAllText(_statePath), JsonDefaults.Web);
            if (state is null) return;

            foreach (var item in state.Issued ?? new List<IssuedToken>()) _issued[item.Token] = item;
            foreach (var token in state.Revoked ?? new List<string>()) _revoked[token] = 1;
            foreach (var pair in state.InvalidatedBefore ?? new Dictionary<string, long>())
                _invalidatedBefore[pair.Key] = pair.Value;
        }
        catch
        {
            // token 状态文件损坏时从空白状态开始，不影响服务启动
        }
    }

    private void Save()
    {
        lock (_sync)
        {
            var state = new TokenState
            {
                Issued = _issued.Values.OrderByDescending(t => t.IssuedAt).Take(MaxIssuedTokens).ToList(),
                Revoked = _revoked.Keys.Take(MaxIssuedTokens).ToList(),
                InvalidatedBefore = new Dictionary<string, long>(_invalidatedBefore, StringComparer.OrdinalIgnoreCase)
            };

            try
            {
                MockSettingsStore.WriteAtomic(_statePath, JsonSerializer.Serialize(state, JsonDefaults.Pretty));
            }
            catch
            {
                // 持久化失败不影响内存中的 token 校验
            }
        }
    }

    private sealed class TokenState
    {
        public List<IssuedToken>? Issued { get; set; }
        public List<string>? Revoked { get; set; }
        public Dictionary<string, long>? InvalidatedBefore { get; set; }
    }
}