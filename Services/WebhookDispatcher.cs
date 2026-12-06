using System;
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
    string EventName,
    string Title,
    string Message,
    string PlayerName,
    DateTimeOffset Timestamp);

public sealed record PushLogEntry(
    DateTimeOffset Time,
    string EventName,
    string ChannelName,
    bool Success,
    string Detail);

/// <summary>
/// 异步 HTTP Webhook 推送调度器：使用单例 HttpClient + 后台队列，绝不阻塞游戏主线程。
/// </summary>
public sealed class WebhookDispatcher : IDisposable
{
    private const int MaxLogCount = 20;

    private readonly Configuration config;
    private readonly IPluginLog pluginLog;
    private readonly HttpClient httpClient;
    private readonly Channel<(PushChannel Channel, PushPayload Payload)> queue;
    private readonly CancellationTokenSource cts = new();
    private readonly Task workerTask;
    private readonly object logLock = new();
    private readonly List<PushLogEntry> logs = [];

    public WebhookDispatcher(Configuration config, IPluginLog pluginLog)
    {
        this.config = config;
        this.pluginLog = pluginLog;
        this.httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5),
        };
        this.httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("MooglePush/1.0");

        this.queue = Channel.CreateBounded<(PushChannel, PushPayload)>(new BoundedChannelOptions(100)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

        this.workerTask = Task.Run(this.ProcessQueueAsync);
    }

    public void Enqueue(PushPayload payload)
    {
        if (this.cts.IsCancellationRequested)
        {
            return;
        }

        List<PushChannel> enabledChannels;
        lock (this.config)
        {
            enabledChannels = this.config.Channels
                .Where(c => c.Enabled)
                .Select(c => c.Clone())
                .ToList();
        }

        foreach (var channel in enabledChannels)
        {
            this.queue.Writer.TryWrite((channel, payload));
        }
    }

    public async Task<PushLogEntry> SendTestAsync(PushChannel channel, string playerName)
    {
        var snapshot = channel.Clone();
        var payload = new PushPayload(
            EventName: "测试推送",
            Title: "莫古力传书 · 测试消息",
            Message: "库啵！如果你能看到这条消息，说明推送配置已经成功联通啦！",
            PlayerName: string.IsNullOrWhiteSpace(playerName) ? "光之战士" : playerName,
            Timestamp: DateTimeOffset.Now);

        var entry = await this.SendSingleAsync(snapshot, payload, this.cts.Token).ConfigureAwait(false);
        this.AddLog(entry);
        return entry;
    }

    public List<PushLogEntry> GetLogsSnapshot()
    {
        lock (this.logLock)
        {
            return [.. this.logs];
        }
    }

    public void ClearLogs()
    {
        lock (this.logLock)
        {
            this.logs.Clear();
        }
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            await foreach (var (channel, payload) in this.queue.Reader.ReadAllAsync(this.cts.Token).ConfigureAwait(false))
            {
                var entry = await this.SendSingleAsync(channel, payload, this.cts.Token).ConfigureAwait(false);
                this.AddLog(entry);
            }
        }
        catch (OperationCanceledException)
        {
            // 插件卸载时正常退出后台循环
        }
        catch (Exception ex)
        {
            this.pluginLog.Error(ex, "莫古力传书后台推送队列发生未预期异常");
        }
    }

    private void AddLog(PushLogEntry entry)
    {
        lock (this.logLock)
        {
            this.logs.Insert(0, entry);
            if (this.logs.Count > MaxLogCount)
            {
                this.logs.RemoveRange(MaxLogCount, this.logs.Count - MaxLogCount);
            }
        }
    }

    private async Task<PushLogEntry> SendSingleAsync(PushChannel channel, PushPayload payload, CancellationToken cancellationToken)
    {
        var channelName = string.IsNullOrWhiteSpace(channel.Name)
            ? Configuration.GetChannelShortName(channel.Type)
            : channel.Name.Trim();

        try
        {
            using var request = this.BuildHttpRequest(channel, payload, out var buildError);
            if (request == null)
            {
                return new PushLogEntry(DateTimeOffset.Now, payload.EventName, channelName, false, buildError ?? "配置填写不完整，请检查推送地址。");
            }

            using var response = await this.httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var friendlyHttpError = TranslateHttpStatus(response.StatusCode, channel.Type, responseBody);
                this.pluginLog.Warning($"[MooglePush] 推送失败 ({channelName}, {(int)response.StatusCode}): {friendlyHttpError}");
                return new PushLogEntry(DateTimeOffset.Now, payload.EventName, channelName, false, friendlyHttpError);
            }

            if (TryCheckPlatformError(channel.Type, responseBody, out var platformError))
            {
                this.pluginLog.Warning($"[MooglePush] 平台返回业务错误 ({channelName}): {platformError}");
                return new PushLogEntry(DateTimeOffset.Now, payload.EventName, channelName, false, platformError);
            }

            return new PushLogEntry(DateTimeOffset.Now, payload.EventName, channelName, true, "推送成功");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new PushLogEntry(DateTimeOffset.Now, payload.EventName, channelName, false, "插件正在卸载，本次推送已取消。");
        }
        catch (Exception ex)
        {
            var friendlyError = TranslateException(ex, channel.Type);
            this.pluginLog.Warning(ex, $"[MooglePush] 推送异常 ({channelName}): {friendlyError}");
            return new PushLogEntry(DateTimeOffset.Now, payload.EventName, channelName, false, friendlyError);
        }
    }

    private HttpRequestMessage? BuildHttpRequest(PushChannel channel, PushPayload payload, out string? error)
    {
        error = null;
        var rawUrl = channel.Url?.Trim() ?? string.Empty;

        switch (channel.Type)
        {
            case ChannelType.Bark:
            {
                if (string.IsNullOrWhiteSpace(rawUrl))
                {
                    error = "请填写 Bark 推送地址或专属 Key（例如 https://api.day.app/你的Key）。";
                    return null;
                }

                var barkUrl = rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                              rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    ? rawUrl.TrimEnd('/')
                    : $"https://api.day.app/{rawUrl.Trim('/')}";

                if (!TryCreateHttpUri(barkUrl, out var uri))
                {
                    error = "Bark 推送地址格式不正确，请检查是否复制完整（需以 https:// 开头，或只填专属 Key）。";
                    return null;
                }

                var jsonObj = new JObject
                {
                    ["title"] = payload.Title,
                    ["body"] = $"{payload.Message}\n角色：{payload.PlayerName} · {payload.Timestamp:HH:mm:ss}",
                    ["group"] = "莫古力传书",
                };

                var req = new HttpRequestMessage(HttpMethod.Post, uri)
                {
                    Content = new StringContent(jsonObj.ToString(Formatting.None), Encoding.UTF8, "application/json"),
                };
                return req;
            }

            case ChannelType.Feishu:
            {
                if (!TryCreateHttpUri(rawUrl, out var uri))
                {
                    error = "飞书 Webhook 地址格式不正确，请检查是否完整复制了 https://open.feishu.cn/... 链接。";
                    return null;
                }

                var text = $"【{payload.Title}】\n{payload.Message}\n角色：{payload.PlayerName} | 时间：{payload.Timestamp:HH:mm:ss}";
                var jsonObj = new JObject
                {
                    ["msg_type"] = "text",
                    ["content"] = new JObject
                    {
                        ["text"] = text,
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

                var text = $"【{payload.Title}】\n{payload.Message}\n角色：{payload.PlayerName} | 时间：{payload.Timestamp:HH:mm:ss}";
                var jsonObj = new JObject
                {
                    ["msgtype"] = "text",
                    ["text"] = new JObject
                    {
                        ["content"] = text,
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

                var text = $"【{payload.Title}】\n{payload.Message}\n角色：{payload.PlayerName} | 时间：{payload.Timestamp:HH:mm:ss}";
                var jsonObj = new JObject
                {
                    ["msgtype"] = "text",
                    ["text"] = new JObject
                    {
                        ["content"] = text,
                    },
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

                // 如果用户误贴了完整路径，统一回退到根地址再拼接接口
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

                var text = $"【{payload.Title}】\n{payload.Message}\n角色：{payload.PlayerName} | 时间：{payload.Timestamp:HH:mm:ss}";
                var jsonObj = new JObject
                {
                    [channel.OneBotTarget == OneBotTargetType.Group ? "group_id" : "user_id"] = targetId,
                    ["message"] = text,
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

                var template = string.IsNullOrWhiteSpace(channel.CustomBodyTemplate)
                    ? PushChannel.DefaultCustomTemplate
                    : channel.CustomBodyTemplate;

                var bodyText = template
                    .Replace("{{event}}", EscapeJsonInner(payload.EventName), StringComparison.Ordinal)
                    .Replace("{{title}}", EscapeJsonInner(payload.Title), StringComparison.Ordinal)
                    .Replace("{{message}}", EscapeJsonInner(payload.Message), StringComparison.Ordinal)
                    .Replace("{{player}}", EscapeJsonInner(payload.PlayerName), StringComparison.Ordinal)
                    .Replace("{{time}}", EscapeJsonInner(payload.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")), StringComparison.Ordinal);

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

                req.Content = new StringContent(bodyText, Encoding.UTF8, contentType);
                return req;
            }

            default:
                error = "不支持的推送渠道类型。";
                return null;
        }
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
            400 => "请求参数被拒（400）：请检查地址、目标账号或自定义 JSON 格式是否正确。",
            401 or 403 => "密钥或权限错误（401/403）：请检查 Token / 加签密钥是否填错或前后多了空格。",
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
            return type == ChannelType.OneBot
                ? "连接超时（5 秒）：请确认 NapCat / AstrBot / OneBot 服务已启动，且 IP 和端口填写正确。"
                : "连接超时（5 秒）：请检查本地网络、代理设置，或确认目标地址可正常访问。";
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
        this.queue.Writer.TryComplete();

        try
        {
            this.workerTask.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // 忽略关闭时的等待超时或取消异常
        }

        this.httpClient.Dispose();
        this.cts.Dispose();
    }
}
