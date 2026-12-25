using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MooglePush.Services;

public sealed record PushPayload(
    PushEventKind Kind,
    string EventName,
    string Title,
    string Message,
    string PlayerName,
    DateTimeOffset Timestamp,
    bool IsUrgent = false);

public sealed record PushLogEntry(
    DateTimeOffset Time,
    string EventName,
    string ChannelName,
    bool Success,
    string Detail);

public sealed record DispatcherStats(
    int TodaySuccessCount,
    int TodayFailureCount,
    PushLogEntry? LastLog);

/// <summary>
/// 异步 HTTP Webhook 推送调度器：
/// 使用单例 HttpClient + 按渠道隔离的独立异步队列，避免单个慢渠道阻塞其他渠道，绝不阻塞游戏主线程。
/// </summary>
public sealed class WebhookDispatcher : IDisposable
{
    private const int MaxLogCount = 30;
    private const string BrandName = "莫古力传书";

    private readonly Configuration config;
    private readonly IPluginLog pluginLog;
    private readonly HttpClient httpClient;
    private readonly CancellationTokenSource cts = new();
    private readonly ConcurrentDictionary<Guid, ChannelWorker> channelWorkers = new();

    private readonly object logLock = new();
    private readonly List<PushLogEntry> logs = [];
    private DateOnly statsDate = DateOnly.FromDateTime(DateTime.Now);
    private int todaySuccessCount;
    private int todayFailureCount;

    private sealed class ChannelWorker
    {
        public required Channel<(PushChannel Channel, PushPayload Payload)> Queue { get; init; }
        public required Task Task { get; init; }
    }

    public WebhookDispatcher(Configuration config, IPluginLog pluginLog)
    {
        this.config = config;
        this.pluginLog = pluginLog;

        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(5),
        };

        this.httpClient = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(5),
        };
        this.httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("MooglePush/0.3");
    }

    public void Enqueue(PushPayload payload)
    {
        if (this.cts.IsCancellationRequested)
        {
            return;
        }

        var enabledChannels = this.config.SnapshotEnabledChannels(payload.Kind);
        foreach (var channel in enabledChannels)
        {
            var worker = this.GetOrCreateWorker(channel.Id);
            worker.Queue.Writer.TryWrite((channel, payload));
        }
    }

    public async Task<PushLogEntry> SendTestAsync(PushChannel channel, string playerName)
    {
        var snapshot = channel.Clone();
        var payload = new PushPayload(
            Kind: PushEventKind.Test,
            EventName: "测试推送",
            Title: "莫古力传书 · 测试消息",
            Message: "库啵！如果你能看到这条消息，说明推送配置已经成功联通啦！",
            PlayerName: string.IsNullOrWhiteSpace(playerName) ? "光之战士" : playerName,
            Timestamp: DateTimeOffset.Now,
            IsUrgent: false);

        var entry = await this.SendWithOptionalRetryAsync(snapshot, payload, this.cts.Token).ConfigureAwait(false);
        this.AddLog(entry);
        return entry;
    }

    public async Task<List<PushLogEntry>> SendTestToAllEnabledAsync(string playerName)
    {
        var enabledChannels = this.config.SnapshotEnabledChannels(PushEventKind.Test);
        if (enabledChannels.Count == 0)
        {
            return [];
        }

        var tasks = enabledChannels.Select(ch => this.SendTestAsync(ch, playerName)).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return [.. results];
    }

    public List<PushLogEntry> GetLogsSnapshot()
    {
        lock (this.logLock)
        {
            return [.. this.logs];
        }
    }

    public DispatcherStats GetStatsSnapshot()
    {
        lock (this.logLock)
        {
            this.ResetDailyStatsIfNeededLocked();
            return new DispatcherStats(
                this.todaySuccessCount,
                this.todayFailureCount,
                this.logs.Count > 0 ? this.logs[0] : null);
        }
    }

    public void ClearLogs()
    {
        lock (this.logLock)
        {
            this.logs.Clear();
        }
    }

    public void RemoveChannelWorker(Guid channelId)
    {
        if (this.channelWorkers.TryRemove(channelId, out var worker))
        {
            worker.Queue.Writer.TryComplete();
        }
    }

    private ChannelWorker GetOrCreateWorker(Guid channelId)
    {
        return this.channelWorkers.GetOrAdd(channelId, _ =>
        {
            var queue = Channel.CreateBounded<(PushChannel, PushPayload)>(new BoundedChannelOptions(50)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            });

            var task = Task.Run(() => this.ProcessChannelQueueAsync(queue));
            return new ChannelWorker { Queue = queue, Task = task };
        });
    }

    private async Task ProcessChannelQueueAsync(Channel<(PushChannel Channel, PushPayload Payload)> channelQueue)
    {
        try
        {
            await foreach (var (channel, payload) in channelQueue.Reader.ReadAllAsync(this.cts.Token).ConfigureAwait(false))
            {
                var entry = await this.SendWithOptionalRetryAsync(channel, payload, this.cts.Token).ConfigureAwait(false);
                this.AddLog(entry);
            }
        }
        catch (OperationCanceledException)
        {
            // 插件卸载时正常退出后台循环
        }
        catch (Exception ex)
        {
            this.pluginLog.Error(ex, "[MooglePush] 渠道后台推送队列发生未预期异常");
        }
    }

    private void ResetDailyStatsIfNeededLocked()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (this.statsDate != today)
        {
            this.statsDate = today;
            this.todaySuccessCount = 0;
            this.todayFailureCount = 0;
        }
    }

    private void AddLog(PushLogEntry entry)
    {
        lock (this.logLock)
        {
            this.ResetDailyStatsIfNeededLocked();
            if (entry.Success)
            {
                this.todaySuccessCount++;
            }
            else
            {
                this.todayFailureCount++;
            }

            this.logs.Insert(0, entry);
            if (this.logs.Count > MaxLogCount)
            {
                this.logs.RemoveRange(MaxLogCount, this.logs.Count - MaxLogCount);
            }
        }
    }

    private async Task<PushLogEntry> SendWithOptionalRetryAsync(PushChannel channel, PushPayload payload, CancellationToken cancellationToken)
    {
        var (firstEntry, transientFailure) = await this.SendSingleAsync(channel, payload, cancellationToken).ConfigureAwait(false);
        if (firstEntry.Success || !transientFailure || !payload.IsUrgent || !this.config.RetryUrgentOnce || cancellationToken.IsCancellationRequested)
        {
            return firstEntry;
        }

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return firstEntry;
        }

        var (retryEntry, _) = await this.SendSingleAsync(channel, payload, cancellationToken).ConfigureAwait(false);
        if (retryEntry.Success)
        {
            return retryEntry with { Detail = "首次波动后自动重试 1 次成功" };
        }

        return retryEntry with { Detail = $"{retryEntry.Detail}（已自动重试 1 次）" };
    }

    private async Task<(PushLogEntry Entry, bool IsTransientFailure)> SendSingleAsync(
        PushChannel channel,
        PushPayload payload,
        CancellationToken cancellationToken)
    {
        var channelName = string.IsNullOrWhiteSpace(channel.Name)
            ? Configuration.GetChannelShortName(channel.Type)
            : channel.Name.Trim();

        try
        {
            using var request = this.BuildHttpRequest(channel, payload, out var buildError);
            if (request == null)
            {
                var errEntry = new PushLogEntry(DateTimeOffset.Now, payload.EventName, channelName, false, buildError ?? "配置填写不完整，请检查推送地址。");
                return (errEntry, false);
            }

            using var response = await this.httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var friendlyHttpError = TranslateHttpStatus(response.StatusCode, channel.Type, responseBody);
                var isTransient = (int)response.StatusCode is 429 or >= 500;
                this.pluginLog.Warning($"[MooglePush] 推送失败 ({channelName}, {(int)response.StatusCode}): {friendlyHttpError}");
                return (new PushLogEntry(DateTimeOffset.Now, payload.EventName, channelName, false, friendlyHttpError), isTransient);
            }

            if (TryCheckPlatformError(channel.Type, responseBody, out var platformError))
            {
                this.pluginLog.Warning($"[MooglePush] 平台返回业务错误 ({channelName}): {platformError}");
                return (new PushLogEntry(DateTimeOffset.Now, payload.EventName, channelName, false, platformError), false);
            }

            return (new PushLogEntry(DateTimeOffset.Now, payload.EventName, channelName, true, "推送成功"), false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (new PushLogEntry(DateTimeOffset.Now, payload.EventName, channelName, false, "插件正在卸载，本次推送已取消。"), false);
        }
        catch (Exception ex)
        {
            var friendlyError = TranslateException(ex, channel.Type);
            var isTransient = ex is TaskCanceledException or TimeoutException or HttpRequestException;
            this.pluginLog.Warning(ex, $"[MooglePush] 推送异常 ({channelName}): {friendlyError}");
            return (new PushLogEntry(DateTimeOffset.Now, payload.EventName, channelName, false, friendlyError), isTransient);
        }
    }

    private static string FormatBrandedTitle(string rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return BrandName;
        }

        return rawTitle.Contains("莫古力", StringComparison.Ordinal)
            ? rawTitle
            : $"{BrandName} · {rawTitle}";
    }

    private static string FormatStandardTextBody(PushPayload payload)
    {
        var brandedTitle = FormatBrandedTitle(payload.Title);
        return $"【{brandedTitle}】\n{payload.Message}\n角色：{payload.PlayerName} | 时间：{payload.Timestamp:HH:mm:ss}";
    }

    internal static bool TryNormalizeBarkEndpoint(string rawInput, [NotNullWhen(true)] out Uri? endpointUri)
    {
        endpointUri = null;
        var trimmed = rawInput?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var keySegment = trimmed.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(keySegment))
            {
                return false;
            }

            return TryCreateHttpUri($"https://api.day.app/{keySegment}", out endpointUri);
        }

        if (!TryCreateHttpUri(trimmed, out var parsed))
        {
            return false;
        }

        var segments = parsed.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        // 兼容用户从 Bark App 首页直接复制示例链接（如 https://api.day.app/MyKey/这里改成你自己的推送内容）
        var firstSegment = segments[0];
        var builder = new UriBuilder(parsed.Scheme, parsed.Host, parsed.Port)
        {
            Path = "/" + firstSegment,
        };
        endpointUri = builder.Uri;
        return true;
    }

    internal static bool TryParseNtfyEndpoint(string rawInput, [NotNullWhen(true)] out Uri? rootUri, out string topic)
    {
        rootUri = null;
        topic = string.Empty;
        var trimmed = rawInput?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            topic = trimmed.Trim('/');
            if (string.IsNullOrWhiteSpace(topic) || topic.Contains('/'))
            {
                return false;
            }

            return TryCreateHttpUri("https://ntfy.sh/", out rootUri);
        }

        if (!TryCreateHttpUri(trimmed, out var parsed))
        {
            return false;
        }

        var segments = parsed.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        topic = segments[^1];
        var basePath = segments.Length > 1
            ? "/" + string.Join('/', segments[..^1]) + "/"
            : "/";

        var builder = new UriBuilder(parsed.Scheme, parsed.Host, parsed.Port)
        {
            Path = basePath,
        };
        rootUri = builder.Uri;
        return !string.IsNullOrWhiteSpace(topic);
    }

    private HttpRequestMessage? BuildHttpRequest(PushChannel channel, PushPayload payload, out string? error)
    {
        error = null;
        var rawUrl = channel.Url?.Trim() ?? string.Empty;

        switch (channel.Type)
        {
            case ChannelType.Bark:
            {
                if (!TryNormalizeBarkEndpoint(rawUrl, out var uri))
                {
                    error = "Bark 推送地址或专属 Key 格式不正确，请粘贴 App 首页链接（如 https://api.day.app/你的Key）或直接填专属 Key。";
                    return null;
                }

                var jsonObj = new JObject
                {
                    ["title"] = payload.Title,
                    ["body"] = $"{payload.Message}\n角色：{payload.PlayerName} · {payload.Timestamp:HH:mm:ss}",
                    ["group"] = BrandName,
                };

                if (payload.IsUrgent)
                {
                    if (channel.BarkTimeSensitiveForUrgent)
                    {
                        jsonObj["level"] = "timeSensitive";
                    }

                    if (channel.BarkCallRingForUrgent)
                    {
                        jsonObj["call"] = "1";
                        jsonObj["sound"] = "alarm";
                    }
                }

                return new HttpRequestMessage(HttpMethod.Post, uri)
                {
                    Content = new StringContent(jsonObj.ToString(Formatting.None), Encoding.UTF8, "application/json"),
                };
            }

            case ChannelType.Feishu:
            {
                if (!TryCreateHttpUri(rawUrl, out var uri))
                {
                    error = "飞书 Webhook 地址格式不正确，请检查是否完整复制了 https://open.feishu.cn/... 链接。";
                    return null;
                }

                var jsonObj = new JObject
                {
                    ["msg_type"] = "text",
                    ["content"] = new JObject
                    {
                        ["text"] = FormatStandardTextBody(payload),
                    },
                };

                var secret = channel.Secret?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(secret))
                {
                    var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
                    jsonObj["timestamp"] = timestamp;
                    jsonObj["sign"] = ComputeFeishuSign(timestamp, secret);
                }

                return new HttpRequestMessage(HttpMethod.Post, uri)
                {
                    Content = new StringContent(jsonObj.ToString(Formatting.None), Encoding.UTF8, "application/json"),
                };
            }

            case ChannelType.DingTalk:
            {
                if (!TryCreateHttpUri(rawUrl, out var baseUri))
                {
                    error = "钉钉 Webhook 地址格式不正确，请检查是否完整复制了 https://oapi.dingtalk.com/... 链接。";
                    return null;
                }

                var targetUrl = baseUri.ToString();
                var secret = channel.Secret?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(secret))
                {
                    var timestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
                    var sign = ComputeDingTalkSign(timestampMs, secret);
                    var separator = targetUrl.Contains('?') ? "&" : "?";
                    targetUrl = $"{targetUrl}{separator}timestamp={timestampMs}&sign={Uri.EscapeDataString(sign)}";
                }

                var jsonObj = new JObject
                {
                    ["msgtype"] = "text",
                    ["text"] = new JObject
                    {
                        ["content"] = FormatStandardTextBody(payload),
                    },
                };

                return new HttpRequestMessage(HttpMethod.Post, targetUrl)
                {
                    Content = new StringContent(jsonObj.ToString(Formatting.None), Encoding.UTF8, "application/json"),
                };
            }

            case ChannelType.WeCom:
            {
                if (!TryCreateHttpUri(rawUrl, out var uri))
                {
                    error = "企业微信 Webhook 地址格式不正确，请检查是否完整复制了 https://qyapi.weixin.qq.com/... 链接。";
                    return null;
                }

                var jsonObj = new JObject
                {
                    ["msgtype"] = "text",
                    ["text"] = new JObject
                    {
                        ["content"] = FormatStandardTextBody(payload),
                    },
                };

                return new HttpRequestMessage(HttpMethod.Post, uri)
                {
                    Content = new StringContent(jsonObj.ToString(Formatting.None), Encoding.UTF8, "application/json"),
                };
            }

            case ChannelType.Ntfy:
            {
                if (!TryParseNtfyEndpoint(rawUrl, out var rootUri, out var topic))
                {
                    error = "请填写 ntfy 主题名或完整主题链接（例如 https://ntfy.sh/你的专属主题名，或直接填主题名）。";
                    return null;
                }

                var jsonObj = new JObject
                {
                    ["topic"] = topic,
                    ["title"] = FormatBrandedTitle(payload.Title),
                    ["message"] = $"{payload.Message}\n角色：{payload.PlayerName} · {payload.Timestamp:HH:mm:ss}",
                    ["priority"] = payload.IsUrgent ? 5 : 3,
                };

                var req = new HttpRequestMessage(HttpMethod.Post, rootUri)
                {
                    Content = new StringContent(jsonObj.ToString(Formatting.None), Encoding.UTF8, "application/json"),
                };

                var token = channel.Secret?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(token))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                }

                return req;
            }

            case ChannelType.PushPlus:
            {
                var token = ExtractPushPlusToken(rawUrl);
                if (string.IsNullOrWhiteSpace(token))
                {
                    error = "请填写 PushPlus 的用户 Token（在 pushplus.plus 官网登录后直接复制即可）。";
                    return null;
                }

                var jsonObj = new JObject
                {
                    ["token"] = token,
                    ["title"] = FormatBrandedTitle(payload.Title),
                    ["content"] = $"{payload.Message}\n角色：{payload.PlayerName} | 时间：{payload.Timestamp:HH:mm:ss}",
                    ["template"] = "txt",
                };

                return new HttpRequestMessage(HttpMethod.Post, "https://www.pushplus.plus/send")
                {
                    Content = new StringContent(jsonObj.ToString(Formatting.None), Encoding.UTF8, "application/json"),
                };
            }

            case ChannelType.Kook:
            {
                var channelId = rawUrl;
                if (string.IsNullOrWhiteSpace(channelId) || !channelId.All(char.IsDigit))
                {
                    error = "请填写正确的 KOOK 目标文字频道 ID（纯数字，右键频道即可复制 ID）。";
                    return null;
                }

                var botToken = channel.Secret?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(botToken))
                {
                    error = "请填写 KOOK 机器人 Token（在 KOOK 开发者中心“机器人”页面复制）。";
                    return null;
                }

                if (botToken.StartsWith("Bot ", StringComparison.OrdinalIgnoreCase))
                {
                    botToken = botToken[4..].Trim();
                }

                var jsonObj = new JObject
                {
                    ["target_id"] = channelId,
                    ["type"] = 1,
                    ["content"] = FormatStandardTextBody(payload),
                };

                var req = new HttpRequestMessage(HttpMethod.Post, "https://www.kookapp.cn/api/v3/message/create")
                {
                    Content = new StringContent(jsonObj.ToString(Formatting.None), Encoding.UTF8, "application/json"),
                };
                req.Headers.TryAddWithoutValidation("Authorization", $"Bot {botToken}");
                return req;
            }

            case ChannelType.Discord:
            {
                if (!TryCreateHttpUri(rawUrl, out var uri))
                {
                    error = "Discord Webhook 地址格式不正确，请粘贴频道设置里复制的 https://discord.com/api/webhooks/... 链接。";
                    return null;
                }

                var jsonObj = new JObject
                {
                    ["username"] = BrandName,
                    ["content"] = FormatStandardTextBody(payload),
                };

                return new HttpRequestMessage(HttpMethod.Post, uri)
                {
                    Content = new StringContent(jsonObj.ToString(Formatting.None), Encoding.UTF8, "application/json"),
                };
            }

            case ChannelType.OneBot:
            {
                if (string.IsNullOrWhiteSpace(rawUrl))
                {
                    error = "请填写 QQ 机器人接口地址（例如 http://127.0.0.1:3000）。";
                    return null;
                }

                var normalizedBase = rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                     rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    ? rawUrl.TrimEnd('/')
                    : $"http://{rawUrl.TrimEnd('/')}";

                if (!long.TryParse(channel.OneBotTargetId?.Trim(), out var targetId) || targetId <= 0)
                {
                    error = channel.OneBotTarget == OneBotTargetType.Group
                        ? "请填写正确的目标 QQ 群号（纯数字）。"
                        : "请填写正确的接收 QQ 号（纯数字）。";
                    return null;
                }

                var endpoint = channel.OneBotTarget == OneBotTargetType.Group
                    ? "/send_group_msg"
                    : "/send_private_msg";

                if (normalizedBase.EndsWith("/send_private_msg", StringComparison.OrdinalIgnoreCase))
                {
                    normalizedBase = normalizedBase[..^"/send_private_msg".Length];
                }
                else if (normalizedBase.EndsWith("/send_group_msg", StringComparison.OrdinalIgnoreCase))
                {
                    normalizedBase = normalizedBase[..^"/send_group_msg".Length];
                }

                if (!TryCreateHttpUri($"{normalizedBase}{endpoint}", out var uri))
                {
                    error = "OneBot 接口地址格式不正确，请检查 IP 与端口（例如 http://127.0.0.1:3000）。";
                    return null;
                }

                var jsonObj = new JObject
                {
                    [channel.OneBotTarget == OneBotTargetType.Group ? "group_id" : "user_id"] = targetId,
                    ["message"] = FormatStandardTextBody(payload),
                };

                var req = new HttpRequestMessage(HttpMethod.Post, uri)
                {
                    Content = new StringContent(jsonObj.ToString(Formatting.None), Encoding.UTF8, "application/json"),
                };

                var token = channel.Secret?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(token))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                }

                return req;
            }

            case ChannelType.Custom:
            {
                if (!TryCreateHttpUri(rawUrl, out var uri))
                {
                    error = "自定义 Webhook 地址格式不正确，请填写完整的 http:// 或 https:// 地址。";
                    return null;
                }

                var contentType = "application/json";
                var req = new HttpRequestMessage(HttpMethod.Post, uri);

                if (!string.IsNullOrWhiteSpace(channel.CustomHeaders))
                {
                    var lines = channel.CustomHeaders.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                    foreach (var line in lines)
                    {
                        var colonIdx = line.IndexOf(':');
                        if (colonIdx <= 0)
                        {
                            continue;
                        }

                        var headerName = line[..colonIdx].Trim();
                        var headerValue = line[(colonIdx + 1)..].Trim();
                        if (string.IsNullOrEmpty(headerName))
                        {
                            continue;
                        }

                        if (headerName.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                        {
                            contentType = headerValue;
                        }
                        else
                        {
                            req.Headers.TryAddWithoutValidation(headerName, headerValue);
                        }
                    }
                }

                var template = string.IsNullOrWhiteSpace(channel.CustomBodyTemplate)
                    ? PushChannel.DefaultCustomTemplate
                    : channel.CustomBodyTemplate;

                var isJsonBody = contentType.Contains("json", StringComparison.OrdinalIgnoreCase);
                string EncodeVar(string v) => isJsonBody ? EscapeJsonInner(v) : (v ?? string.Empty);

                var bodyText = template
                    .Replace("{{event}}", EncodeVar(payload.EventName), StringComparison.Ordinal)
                    .Replace("{{title}}", EncodeVar(payload.Title), StringComparison.Ordinal)
                    .Replace("{{message}}", EncodeVar(payload.Message), StringComparison.Ordinal)
                    .Replace("{{player}}", EncodeVar(payload.PlayerName), StringComparison.Ordinal)
                    .Replace("{{time}}", EncodeVar(payload.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")), StringComparison.Ordinal)
                    .Replace("{{urgent}}", payload.IsUrgent ? "true" : "false", StringComparison.Ordinal);

                req.Content = new StringContent(bodyText, Encoding.UTF8, contentType);
                return req;
            }

            default:
                error = "不支持的推送渠道类型。";
                return null;
        }
    }

    private static string ExtractPushPlusToken(string rawInput)
    {
        var trimmed = rawInput?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return string.Empty;
        }

        if (TryCreateHttpUri(trimmed, out var uri))
        {
            var query = uri.Query.TrimStart('?');
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0 && pair[..eq].Equals("token", StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(pair[(eq + 1)..]).Trim();
                }
            }
        }

        return trimmed;
    }

    private static bool TryCreateHttpUri(string url, [NotNullWhen(true)] out Uri? uri)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var parsed) &&
            (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
        {
            uri = parsed;
            return true;
        }

        uri = null;
        return false;
    }

    private static string ComputeFeishuSign(string timestamp, string secret)
    {
        var stringToSign = $"{timestamp}\n{secret}";
        var keyBytes = Encoding.UTF8.GetBytes(stringToSign);
        using var hmac = new HMACSHA256(keyBytes);
        var hash = hmac.ComputeHash([]);
        return Convert.ToBase64String(hash);
    }

    private static string ComputeDingTalkSign(string timestampMs, string secret)
    {
        var stringToSign = $"{timestampMs}\n{secret}";
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var dataBytes = Encoding.UTF8.GetBytes(stringToSign);
        using var hmac = new HMACSHA256(keyBytes);
        var hash = hmac.ComputeHash(dataBytes);
        return Convert.ToBase64String(hash);
    }

    private static string EscapeJsonInner(string value)
    {
        var serialized = JsonConvert.ToString(value ?? string.Empty);
        return serialized.Length >= 2 ? serialized[1..^1] : string.Empty;
    }

    private static bool TryCheckPlatformError(ChannelType type, string responseBody, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return false;
        }

        JObject? obj;
        try
        {
            obj = JObject.Parse(responseBody);
        }
        catch
        {
            return false;
        }

        switch (type)
        {
            case ChannelType.Bark:
            {
                var code = obj["code"]?.Value<int?>();
                if (code.HasValue && code.Value != 200)
                {
                    var msg = obj["message"]?.Value<string>() ?? "未知错误";
                    error = $"Bark 返回错误（{code.Value}）：请检查专属 Key 或链接是否失效（{msg}）。";
                    return true;
                }
                return false;
            }

            case ChannelType.Feishu:
            {
                var code = obj["code"]?.Value<int?>() ?? obj["StatusCode"]?.Value<int?>();
                if (code.HasValue && code.Value != 0)
                {
                    var msg = obj["msg"]?.Value<string>() ?? obj["StatusMessage"]?.Value<string>() ?? string.Empty;
                    if (code.Value == 19021 || msg.Contains("sign", StringComparison.OrdinalIgnoreCase))
                    {
                        error = "飞书签名校验失败：请检查“签名校验密钥”是否填错或前后多了空格。";
                    }
                    else if (msg.Contains("Key Words", StringComparison.OrdinalIgnoreCase) || code.Value == 19024)
                    {
                        error = "飞书自定义关键词拦截：请在飞书机器人安全设置中勾选“签名校验”或添加关键词“莫古力”。";
                    }
                    else
                    {
                        error = $"飞书返回错误（错误码 {code.Value}）：请检查机器人安全设置与链接是否有效。";
                    }
                    return true;
                }
                return false;
            }

            case ChannelType.DingTalk:
            {
                var errCode = obj["errcode"]?.Value<int?>();
                if (errCode.HasValue && errCode.Value != 0)
                {
                    var errMsg = obj["errmsg"]?.Value<string>() ?? string.Empty;
                    if (errCode.Value == 310000)
                    {
                        if (errMsg.Contains("sign", StringComparison.OrdinalIgnoreCase))
                        {
                            error = "钉钉加签验证失败：请检查“加签密钥”是否填写正确（SEC 开头的完整密钥）。";
                        }
                        else if (errMsg.Contains("keywords", StringComparison.OrdinalIgnoreCase))
                        {
                            error = "钉钉关键词拦截：请在钉钉机器人安全设置中选择“加签”，或添加自定义关键词“莫古力”。";
                        }
                        else
                        {
                            error = $"钉钉安全校验未通过：{errMsg}";
                        }
                    }
                    else
                    {
                        error = $"钉钉返回错误（错误码 {errCode.Value}）：请检查 Webhook 地址和机器人状态。";
                    }
                    return true;
                }
                return false;
            }

            case ChannelType.WeCom:
            {
                var errCode = obj["errcode"]?.Value<int?>();
                if (errCode.HasValue && errCode.Value != 0)
                {
                    error = errCode.Value == 93000
                        ? "企业微信地址无效或机器人已被移除，请重新复制 Webhook 链接。"
                        : $"企业微信返回错误（错误码 {errCode.Value}）：请检查推送地址是否完整。";
                    return true;
                }
                return false;
            }

            case ChannelType.PushPlus:
            {
                var code = obj["code"]?.Value<int?>();
                if (code.HasValue && code.Value != 200)
                {
                    var msg = obj["msg"]?.Value<string>() ?? "未知错误";
                    error = code.Value == 900
                        ? "PushPlus Token 无效：请重新在 pushplus.plus 官网复制您的 Token。"
                        : $"PushPlus 返回错误（{code.Value}）：{msg}";
                    return true;
                }
                return false;
            }

            case ChannelType.Kook:
            {
                var code = obj["code"]?.Value<int?>();
                if (code.HasValue && code.Value != 0)
                {
                    var msg = obj["message"]?.Value<string>() ?? "未知错误";
                    error = code.Value switch
                    {
                        401 => "KOOK 机器人 Token 无效：请检查是否复制完整或机器人是否已重置 Token。",
                        403 or 40300 => "KOOK 机器人没有发言权限：请确认机器人已加入该服务器，且在目标文字频道拥有“查看频道”与“发送消息”权限。",
                        40000 => $"KOOK 参数错误：请检查目标文字频道 ID 是否填写正确（{msg}）。",
                        _ => $"KOOK 返回错误（{code.Value}）：{msg}",
                    };
                    return true;
                }
                return false;
            }

            case ChannelType.OneBot:
            {
                var retCode = obj["retcode"]?.Value<int?>();
                var status = obj["status"]?.Value<string>();
                if ((retCode.HasValue && retCode.Value != 0) ||
                    string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase))
                {
                    error = $"QQ 机器人发送失败（retcode={retCode?.ToString() ?? "未知"}）：请确认机器人已登录、好友/群聊存在且账号未被风控。";
                    return true;
                }
                return false;
            }

            default:
                return false;
        }
    }

    private static string TranslateHttpStatus(HttpStatusCode statusCode, ChannelType type, string responseBody)
    {
        if (TryCheckPlatformError(type, responseBody, out var platformMsg))
        {
            return platformMsg;
        }

        return (int)statusCode switch
        {
            400 => "请求参数被拒（400）：请检查地址、目标账号/频道或自定义 JSON 格式是否正确。",
            401 or 403 => type == ChannelType.Kook
                ? "KOOK 鉴权或权限失败（401/403）：请检查 Bot Token 是否正确，以及机器人是否在目标频道有发言权限。"
                : "密钥或权限错误（401/403）：请检查 Token / 加签密钥是否填错或前后多了空格。",
            404 => "地址不对（404）：请检查推送链接是否复制完整，或确认机器人服务路径是否正确。",
            429 => "发送太频繁（429）：触发平台限流，请在常规设置中调大冷却秒数后再试。",
            >= 500 and < 600 => $"目标服务器暂时不可用（{(int)statusCode}）：对方平台或本地机器人服务出现异常，请稍后再试。",
            _ => $"推送失败（HTTP {(int)statusCode}）：请检查推送地址与网络环境是否正常。",
        };
    }

    private static string TranslateException(Exception ex, ChannelType type)
    {
        if (ex is TaskCanceledException || ex is TimeoutException)
        {
            return type switch
            {
                ChannelType.OneBot => "连接超时（5 秒）：请确认 NapCat / AstrBot / OneBot 服务已启动，且 IP 和端口填写正确。",
                ChannelType.Discord => "连接 Discord 超时（5 秒）：请检查本地代理或网络是否能够正常访问 discord.com。",
                _ => "连接超时（5 秒）：请检查本地网络、代理设置，或确认目标地址可正常访问。",
            };
        }

        if (ex is HttpRequestException httpEx)
        {
            var msg = httpEx.Message;
            if (msg.Contains("actively refused", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("拒绝", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("connection refused", StringComparison.OrdinalIgnoreCase))
            {
                return "目标拒绝连接：请确认本地或远程机器人（如 NapCat / AstrBot）已经启动并监听对应端口。";
            }

            if (msg.Contains("No such host", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("Name or service not known", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("不知道这样的主机", StringComparison.OrdinalIgnoreCase))
            {
                return "域名无法解析：请检查推送链接中的域名是否拼写有误，或检查网络 DNS 是否正常。";
            }

            if (msg.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("TLS", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("certificate", StringComparison.OrdinalIgnoreCase))
            {
                return "HTTPS 证书验证失败：请确认链接协议（http/https）是否填写正确。";
            }

            return "网络连接失败：无法连接到推送服务器，请检查网络或防火墙设置。";
        }

        return "推送时发生异常：请检查推送地址和参数是否填写完整。";
    }

    public void Dispose()
    {
        this.cts.Cancel();

        foreach (var worker in this.channelWorkers.Values)
        {
            worker.Queue.Writer.TryComplete();
        }

        try
        {
            var tasks = this.channelWorkers.Values.Select(w => w.Task).ToArray();
            if (tasks.Length > 0)
            {
                Task.WaitAll(tasks, TimeSpan.FromSeconds(1));
            }
        }
        catch
        {
            // 忽略关闭时的等待超时或取消异常
        }

        this.httpClient.Dispose();
        this.cts.Dispose();
    }
}
