using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using IMMock.Infrastructure;

namespace IMMock.App;

/// <summary>一次平台调用产生的消息记录。</summary>
public sealed class MessageRecord
{
    public long Id { get; set; }

    /// <summary>feishu / dingtalk / wecom</summary>
    public string Platform { get; set; } = "";

    /// <summary>产生这条记录的接口，例如 im.v1.messages / work_notify / message.send</summary>
    public string Api { get; set; } = "";

    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>app_id / appkey / corpid</summary>
    public string AppId { get; set; } = "";

    /// <summary>钉钉 / 企微的应用 agentid（有则记录）</summary>
    public string AgentId { get; set; } = "";

    /// <summary>接收人展示文本，多个用逗号分隔</summary>
    public string Recipients { get; set; } = "";

    /// <summary>消息类型：text / markdown / card / action_card / oa / image / task / todo / textcard ...</summary>
    public string Kind { get; set; } = "";

    public string Title { get; set; } = "";

    /// <summary>列表页摘要（纯文本）</summary>
    public string Summary { get; set; } = "";

    /// <summary>平台原始消息体（JSON 字符串），前端按平台还原渲染</summary>
    public string Payload { get; set; } = "";

    /// <summary>消息里的跳转链接（有则记录）</summary>
    public string? Url { get; set; }

    /// <summary>按钮文案（有则记录）</summary>
    public string? ButtonText { get; set; }

    /// <summary>media_id（钉钉图片消息）</summary>
    public string? MediaId { get; set; }

    /// <summary>平台返回的消息 ID / 任务 ID</summary>
    public string? MessageId { get; set; }

    /// <summary>平台返回的 task_id（钉钉工作通知）</summary>
    public string? TaskId { get; set; }

    /// <summary>accepted / failed / recalled / deleted</summary>
    public string Status { get; set; } = "accepted";

    public string? Error { get; set; }

    /// <summary>调用方的原始请求（method/path/query/headers/body）</summary>
    public string? Request { get; set; }

    /// <summary>返回给调用方的响应 JSON</summary>
    public string? Response { get; set; }

    public bool Recalled { get; set; }

    /// <summary>在管理界面被删除，详情和统计都不再显示；记录本身保留以便重启后不“复活”。</summary>
    public bool Hidden { get; set; }
}

/// <summary>
/// 消息仓库：内存保存，可异步追加到 data/messages.jsonl；重启后自动加载。
/// </summary>
public sealed class MessageStore : IHostedService, IDisposable
{
    private readonly MockSettingsStore _settings;
    private readonly string _messageFile;
    private readonly object _sync = new();
    private readonly List<MessageRecord> _messages = new();
    private readonly Channel<StoreCommand> _channel =
        Channel.CreateUnbounded<StoreCommand>(new UnboundedChannelOptions { SingleReader = true });

    private Task? _writerTask;
    private StreamWriter? _writer;
    private long _nextId;

    public MessageStore(MockSettingsStore settings)
    {
        _settings = settings;
        _messageFile = Path.Combine(settings.DataDir, "messages.jsonl");
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Load();
        _writerTask = Task.Run(WriteLoopAsync, CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _channel.Writer.TryComplete();
        if (_writerTask is not null)
        {
            try { await _writerTask.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken); }
            catch { /* ignore */ }
        }

        _writer?.Dispose();
        _writer = null;
    }

    public MessageRecord Add(Action<MessageRecord> configure)
    {
        var record = new MessageRecord();
        configure(record);

        MessageRecord snapshot;
        lock (_sync)
        {
            record.Id = ++_nextId;
            if (record.ReceivedAt == default) record.ReceivedAt = DateTimeOffset.UtcNow;
            _messages.Add(record);

            var max = _settings.Current.MaxMessages;
            if (_messages.Count > max) _messages.RemoveRange(0, _messages.Count - max);

            snapshot = Clone(record);
        }

        _channel.Writer.TryWrite(new AppendCommand(snapshot!));
        return record;
    }

    public MessageRecord? Get(long id)
    {
        lock (_sync) return _messages.FirstOrDefault(m => m.Id == id && !m.Hidden);
    }

    public MessageRecord? FindByMessageId(string platform, string messageId)
    {
        lock (_sync)
            return _messages.LastOrDefault(m => m.Platform == platform && !m.Hidden
                                                && string.Equals(m.MessageId, messageId, StringComparison.Ordinal));
    }

    public MessageRecord? FindByTaskId(string platform, string taskId)
    {
        lock (_sync)
            return _messages.LastOrDefault(m => m.Platform == platform && !m.Hidden
                                                && string.Equals(m.TaskId, taskId, StringComparison.Ordinal));
    }

    public MessageRecord? Update(long id, Action<MessageRecord> update)
    {
        MessageRecord? snapshot = null;
        MessageRecord? result;
        lock (_sync)
        {
            var record = _messages.FirstOrDefault(m => m.Id == id);
            if (record is null) return null;
            update(record);
            snapshot = Clone(record);
            result = record;
        }

        // 状态变化（撤回、完成、响应）也写一条同 ID 的记录，加载时后写覆盖先写
        _channel.Writer.TryWrite(new AppendCommand(snapshot!));
        return result;
    }

    public MessageRecord? UpdateByMessageId(string platform, string messageId, Action<MessageRecord> update)
    {
        MessageRecord? snapshot = null;
        MessageRecord? result;
        lock (_sync)
        {
            var record = _messages.LastOrDefault(m => m.Platform == platform
                                                      && string.Equals(m.MessageId, messageId, StringComparison.Ordinal));
            if (record is null) return null;
            update(record);
            snapshot = Clone(record);
            result = record;
        }

        _channel.Writer.TryWrite(new AppendCommand(snapshot!));
        return result;
    }

    public MessageRecord? UpdateByTaskId(string platform, string taskId, Action<MessageRecord> update)
    {
        MessageRecord? snapshot = null;
        MessageRecord? result;
        lock (_sync)
        {
            var record = _messages.LastOrDefault(m => m.Platform == platform
                                                      && string.Equals(m.TaskId, taskId, StringComparison.Ordinal));
            if (record is null) return null;
            update(record);
            snapshot = Clone(record);
            result = record;
        }

        _channel.Writer.TryWrite(new AppendCommand(snapshot!));
        return result;
    }

    public MessageQueryResult Query(string? platform, string? search, long afterId, int limit)
    {
        limit = Math.Clamp(limit, 1, 1000);

        lock (_sync)
        {
            IEnumerable<MessageRecord> query = _messages.Where(m => !m.Hidden);

            if (!string.IsNullOrWhiteSpace(platform))
                query = query.Where(m => string.Equals(m.Platform, platform, StringComparison.OrdinalIgnoreCase));

            if (afterId > 0)
                query = query.Where(m => m.Id > afterId);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var terms = search.Trim();
                query = query.Where(m =>
                    Contains(m.Title, terms) ||
                    Contains(m.Summary, terms) ||
                    Contains(m.Recipients, terms) ||
                    Contains(m.Payload, terms) ||
                    Contains(m.AppId, terms));
            }

            var items = query
                .OrderByDescending(m => m.Id)
                .Take(limit)
                .Select(Clone)
                .ToList();

            return new MessageQueryResult
            {
                Items = items,
                Total = _messages.Count(m => !m.Hidden),
                LastId = _messages.Count(m => !m.Hidden) == 0 ? 0 : _messages.Where(m => !m.Hidden).Max(m => m.Id),
                Counts = new Dictionary<string, int>
                {
                    ["all"] = _messages.Count(m => !m.Hidden),
                    ["feishu"] = _messages.Count(m => m.Platform == "feishu" && !m.Hidden),
                    ["dingtalk"] = _messages.Count(m => m.Platform == "dingtalk" && !m.Hidden),
                    ["wecom"] = _messages.Count(m => m.Platform == "wecom" && !m.Hidden)
                }
            };
        }
    }

    public int Count
    {
        get { lock (_sync) return _messages.Count(m => !m.Hidden); }
    }

    public void Clear()
    {
        lock (_sync) _messages.Clear();
        _channel.Writer.TryWrite(ClearCommand.Instance);
    }

    public bool Delete(long id)
    {
        MessageRecord? snapshot = null;
        lock (_sync)
        {
            var record = _messages.FirstOrDefault(m => m.Id == id && !m.Hidden);
            if (record is null) return false;
            record.Hidden = true;
            snapshot = Clone(record);
        }

        _channel.Writer.TryWrite(new AppendCommand(snapshot!));
        return true;
    }

    public IReadOnlyList<MessageRecord> Snapshot()
    {
        lock (_sync) return _messages.Where(m => !m.Hidden).Select(Clone).ToList();
    }

    private static bool Contains(string? value, string term) =>
        value is not null && value.Contains(term, StringComparison.OrdinalIgnoreCase);

    private static MessageRecord Clone(MessageRecord source) =>
        JsonSerializer.Deserialize<MessageRecord>(JsonSerializer.Serialize(source, JsonDefaults.Compact), JsonDefaults.Web)!;

    private void Load()
    {
        if (!File.Exists(_messageFile)) return;

        var byId = new Dictionary<long, MessageRecord>();
        try
        {
            foreach (var line in File.ReadLines(_messageFile, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var record = JsonSerializer.Deserialize<MessageRecord>(line, JsonDefaults.Web);
                    // 同一个 ID 写了多条时，后写的（状态更新）覆盖先写的
                    if (record is not null) byId[record.Id] = record;
                }
                catch
                {
                    // 跳过损坏的行
                }
            }
        }
        catch
        {
            return;
        }

        var records = byId.Values.OrderBy(r => r.Id).ToList();
        var max = _settings.Current.MaxMessages;
        if (records.Count > max) records = records.Skip(records.Count - max).ToList();

        lock (_sync)
        {
            _messages.AddRange(records);
            _nextId = _messages.Count == 0 ? 0 : _messages.Max(m => m.Id);
        }
    }

    private async Task WriteLoopAsync()
    {
        await foreach (var command in _channel.Reader.ReadAllAsync())
        {
            try
            {
                switch (command)
                {
                    case AppendCommand append:
                        if (!_settings.Current.PersistMessages) continue;
                        EnsureWriter();
                        await _writer!.WriteLineAsync(JsonSerializer.Serialize(append.Record, JsonDefaults.Compact));
                        break;

                    case ClearCommand:
                        CloseWriter();
                        if (File.Exists(_messageFile)) File.Delete(_messageFile);
                        break;
                }
            }
            catch
            {
                // 写文件失败不能影响主流程
            }
        }

        CloseWriter();
    }

    private void EnsureWriter()
    {
        if (_writer is not null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_messageFile)!);
        _writer = new StreamWriter(_messageFile, append: true, Encoding.UTF8) { AutoFlush = true };
    }

    private void CloseWriter()
    {
        _writer?.Flush();
        _writer?.Dispose();
        _writer = null;
    }

    public void Dispose()
    {
        CloseWriter();
    }

    private abstract record StoreCommand;

    private sealed record AppendCommand(MessageRecord Record) : StoreCommand;

    private sealed record ClearCommand : StoreCommand
    {
        public static readonly ClearCommand Instance = new();
    }
}

public sealed class MessageQueryResult
{
    public List<MessageRecord> Items { get; set; } = new();
    public int Total { get; set; }
    public long LastId { get; set; }
    public Dictionary<string, int> Counts { get; set; } = new();
}