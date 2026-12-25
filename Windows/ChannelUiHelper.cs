using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using MooglePush.Services;

namespace MooglePush.Windows;

/// <summary>
/// 新手向导与主配置窗口共用的渠道表单、校验及教程渲染助手。
/// 预设渠道严格隐藏 JSON 模板与 Headers，仅在 Custom 模式下展开。
/// </summary>
internal static class ChannelUiHelper
{
    public static readonly Vector4 ColorMuted = new(0.68f, 0.72f, 0.78f, 1.0f);
    public static readonly Vector4 ColorSuccess = new(0.35f, 0.88f, 0.48f, 1.0f);
    public static readonly Vector4 ColorError = new(0.96f, 0.42f, 0.42f, 1.0f);
    public static readonly Vector4 ColorWarning = new(0.98f, 0.78f, 0.32f, 1.0f);
    public static readonly Vector4 ColorAccent = new(0.45f, 0.78f, 1.0f, 1.0f);

    /// <summary>
    /// 自动换行的彩色文本，避免在高 DPI / 200% 缩放下右侧文字被裁切。
    /// </summary>
    public static void TextWrappedColored(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    /// <summary>
    /// 根据文本长度与当前 ImGui 缩放自动计算按钮尺寸，防止高缩放下文字截断或溢出。
    /// </summary>
    public static bool ScaledButton(string label, float minWidthLogical = 0f, float heightMultiplier = 1.25f)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var style = ImGui.GetStyle();
        var visibleLabel = label;
        var hashIdx = label.IndexOf("##", StringComparison.Ordinal);
        if (hashIdx >= 0)
        {
            visibleLabel = label[..hashIdx];
        }

        var textWidth = ImGui.CalcTextSize(visibleLabel).X + style.FramePadding.X * 2f + 10f * scale;
        var width = Math.Max(minWidthLogical * scale, textWidth);
        var height = ImGui.GetFrameHeight() * heightMultiplier;
        return ImGui.Button(label, new Vector2(width, height));
    }

    /// <summary>
    /// 在向导或测试前快速校验必填项是否完整，返回通俗中文错误提示。
    /// </summary>
    public static string? ValidateChannelQuick(PushChannel channel)
    {
        var url = channel.Url?.Trim() ?? string.Empty;
        var secret = channel.Secret?.Trim() ?? string.Empty;

        return channel.Type switch
        {
            ChannelType.Bark => WebhookDispatcher.TryNormalizeBarkEndpoint(url, out _)
                ? null
                : "请先填写 Bark 推送地址或专属 Key（例如 https://api.day.app/你的Key）。",

            ChannelType.Feishu => IsHttpUrl(url)
                ? null
                : "请填写完整的飞书机器人 Webhook 地址（以 https:// 开头）。",

            ChannelType.DingTalk => IsHttpUrl(url)
                ? null
                : "请填写完整的钉钉机器人 Webhook 地址（以 https:// 开头）。",

            ChannelType.WeCom => IsHttpUrl(url)
                ? null
                : "请填写完整的企业微信机器人 Webhook 地址（以 https:// 开头）。",

            ChannelType.Ntfy => WebhookDispatcher.TryParseNtfyEndpoint(url, out _, out _)
                ? null
                : "请填写 ntfy 主题名或完整主题链接（例如 https://ntfy.sh/你的专属主题名）。",

            ChannelType.PushPlus => string.IsNullOrWhiteSpace(url)
                ? "请填写 PushPlus 的用户 Token。"
                : null,

            ChannelType.Kook => string.IsNullOrWhiteSpace(url) || !url.All(char.IsDigit)
                ? "请填写纯数字的 KOOK 文字频道 ID。"
                : (string.IsNullOrWhiteSpace(secret) ? "请填写 KOOK 机器人的 Token。" : null),

            ChannelType.Discord => IsHttpUrl(url)
                ? null
                : "请填写完整的 Discord Webhook 地址（以 https:// 开头）。",

            ChannelType.OneBot => string.IsNullOrWhiteSpace(url)
                ? "请填写 OneBot HTTP 接口地址（如 http://127.0.0.1:3000）。"
                : (!long.TryParse(channel.OneBotTargetId?.Trim(), out var id) || id <= 0
                    ? (channel.OneBotTarget == OneBotTargetType.Group ? "请填写纯数字的目标 QQ 群号。" : "请填写纯数字的接收 QQ 号。")
                    : null),

            ChannelType.Custom => IsHttpUrl(url)
                ? null
                : "请填写完整的自定义 Webhook 请求地址（http:// 或 https:// 开头）。",

            _ => "不支持的渠道类型。",
        };
    }

    private static bool IsHttpUrl(string value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    /// <summary>
    /// 绘制渠道核心配置项。返回值表示字段值是否有改动（用于外部持久化）。
    /// </summary>
    public static bool DrawChannelCoreFields(PushChannel channel, bool maskSensitive, out bool shouldSaveImmediately)
    {
        var changed = false;
        shouldSaveImmediately = false;
        var scale = ImGuiHelpers.GlobalScale;
        var secretFlags = maskSensitive ? ImGuiInputTextFlags.Password : ImGuiInputTextFlags.None;

        switch (channel.Type)
        {
            case ChannelType.Bark:
            {
                ImGui.TextWrapped("Bark 推送链接或专属 Key");
                var url = channel.Url;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##BarkUrl", ref url, 512, secretFlags))
                {
                    channel.Url = url;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                TextWrappedColored(ColorMuted, "提示：直接粘贴 App 首页复制的链接（即使后面带示例文字也会自动清洗），或只填专属 Key 均可。");

                ImGui.Spacing();
                var timeSensitive = channel.BarkTimeSensitiveForUrgent;
                if (ImGui.Checkbox("排本弹窗/招募满员设为时效性通知（可突破 iOS 专注模式）##BarkTimeSensitive", ref timeSensitive))
                {
                    channel.BarkTimeSensitiveForUrgent = timeSensitive;
                    changed = true;
                    shouldSaveImmediately = true;
                }

                var callRing = channel.BarkCallRingForUrgent;
                if (ImGui.Checkbox("排本弹窗/招募满员启用持续响铃（30 秒闹铃，防漏排本）##BarkCallRing", ref callRing))
                {
                    channel.BarkCallRingForUrgent = callRing;
                    changed = true;
                    shouldSaveImmediately = true;
                }

                break;
            }

            case ChannelType.Feishu:
            {
                ImGui.TextWrapped("飞书机器人 Webhook 地址");
                var url = channel.Url;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##FeishuUrl", ref url, 512, secretFlags))
                {
                    channel.Url = url;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                ImGui.Spacing();
                ImGui.TextWrapped("签名校验密钥（选填，推荐开启以提升安全性）");
                var secret = channel.Secret;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##FeishuSecret", ref secret, 256, secretFlags))
                {
                    channel.Secret = secret;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                TextWrappedColored(ColorMuted, "提示：插件发出的消息会自动附带“莫古力传书”前缀；安全设置选“自定义关键词”填“莫古力”即可免填密钥。");
                break;
            }

            case ChannelType.DingTalk:
            {
                ImGui.TextWrapped("钉钉机器人 Webhook 地址");
                var url = channel.Url;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##DingTalkUrl", ref url, 512, secretFlags))
                {
                    channel.Url = url;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                ImGui.Spacing();
                ImGui.TextWrapped("加签密钥（若钉钉安全设置选择了“加签”则必填，SEC 开头）");
                var secret = channel.Secret;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##DingTalkSecret", ref secret, 256, secretFlags))
                {
                    channel.Secret = secret;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                TextWrappedColored(ColorMuted, "提示：插件消息自动包含“莫古力传书”；若钉钉安全设置选“自定义关键词”填“莫古力”，即可留空加签密钥。");
                break;
            }

            case ChannelType.WeCom:
            {
                ImGui.TextWrapped("企业微信机器人 Webhook 地址");
                var url = channel.Url;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##WeComUrl", ref url, 512, secretFlags))
                {
                    channel.Url = url;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                TextWrappedColored(ColorMuted, "提示：完整复制群机器人提供的 https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=... 即可。");
                break;
            }

            case ChannelType.Ntfy:
            {
                ImGui.TextWrapped("ntfy 主题链接或专属主题名");
                var url = channel.Url;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##NtfyUrl", ref url, 512, secretFlags))
                {
                    channel.Url = url;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                ImGui.Spacing();
                ImGui.TextWrapped("访问令牌 Access Token（选填，仅自建或加密主题需要）");
                var secret = channel.Secret;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##NtfySecret", ref secret, 256, secretFlags))
                {
                    channel.Secret = secret;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                TextWrappedColored(ColorMuted, "提示：直接填 https://ntfy.sh/一串随机主题名（不要太简单，避免被别人猜到），或填自建 ntfy 地址。排本/满员会自动发最高优先级通知！");
                break;
            }

            case ChannelType.PushPlus:
            {
                ImGui.TextWrapped("PushPlus 用户 Token（微信接收）");
                var url = channel.Url;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##PushPlusToken", ref url, 512, secretFlags))
                {
                    channel.Url = url;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                TextWrappedColored(ColorMuted, "提示：粘贴 pushplus.plus 官网个人中心里的 Token 即可通过微信公众号直接收到提醒。");
                break;
            }

            case ChannelType.Kook:
            {
                ImGui.TextWrapped("KOOK 目标文字频道 ID（纯数字）");
                var url = channel.Url;
                ImGui.SetNextItemWidth(Math.Min(280f * scale, ImGui.GetContentRegionAvail().X));
                if (ImGui.InputText("##KookChannelId", ref url, 64))
                {
                    channel.Url = url;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                ImGui.Spacing();
                ImGui.TextWrapped("KOOK 机器人 Token（必填）");
                var secret = channel.Secret;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##KookToken", ref secret, 256, secretFlags))
                {
                    channel.Secret = secret;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                TextWrappedColored(ColorMuted, "提示：请确认机器人已邀请进目标服务器，且在该文字频道拥有“查看频道”和“发送消息”权限。");
                break;
            }

            case ChannelType.Discord:
            {
                ImGui.TextWrapped("Discord 频道 Webhook 地址");
                var url = channel.Url;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##DiscordUrl", ref url, 512, secretFlags))
                {
                    channel.Url = url;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                TextWrappedColored(ColorMuted, "提示：在 Discord 频道设置 → 整合 → Webhook 中新建并复制链接即可。国内网络需确保本机代理可访问 Discord。");
                break;
            }

            case ChannelType.OneBot:
            {
                ImGui.TextWrapped("OneBot HTTP 接口地址（如 NapCat / AstrBot）");
                var url = channel.Url;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##OneBotUrl", ref url, 512))
                {
                    channel.Url = url;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                ImGui.Spacing();
                ImGui.TextUnformatted("接收消息方式：");
                ImGui.SameLine();
                var isPrivate = channel.OneBotTarget == OneBotTargetType.Private;
                if (ImGui.RadioButton("私聊 QQ##OneBotPrivate", isPrivate))
                {
                    channel.OneBotTarget = OneBotTargetType.Private;
                    changed = true;
                    shouldSaveImmediately = true;
                }

                ImGui.SameLine();
                if (ImGui.RadioButton("发送到 QQ 群##OneBotGroup", !isPrivate))
                {
                    channel.OneBotTarget = OneBotTargetType.Group;
                    changed = true;
                    shouldSaveImmediately = true;
                }

                ImGui.Spacing();
                ImGui.TextWrapped(channel.OneBotTarget == OneBotTargetType.Group ? "目标 QQ 群号" : "接收通知的 QQ 号");
                var targetId = channel.OneBotTargetId;
                ImGui.SetNextItemWidth(Math.Min(240f * scale, ImGui.GetContentRegionAvail().X));
                if (ImGui.InputText("##OneBotTargetId", ref targetId, 32))
                {
                    channel.OneBotTargetId = targetId;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                ImGui.Spacing();
                ImGui.TextWrapped("访问令牌 Token（选填，若机器人设置了 Token 请填写）");
                var secret = channel.Secret;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##OneBotSecret", ref secret, 256, secretFlags))
                {
                    channel.Secret = secret;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                break;
            }

            case ChannelType.Custom:
            {
                ImGui.TextWrapped("Webhook 请求地址（支持 HTTP / HTTPS POST）");
                var url = channel.Url;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##CustomUrl", ref url, 512, secretFlags))
                {
                    channel.Url = url;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                ImGui.Spacing();
                ImGui.TextWrapped("自定义请求头 Headers（选填，每行一个，格式如 Authorization: Bearer xxx）");
                var headers = channel.CustomHeaders;
                if (ImGui.InputTextMultiline("##CustomHeaders", ref headers, 2048, new Vector2(-1, 70f * scale)))
                {
                    channel.CustomHeaders = headers;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                ImGui.Spacing();
                ImGui.TextWrapped("自定义请求体模板（默认 JSON）");
                var template = channel.CustomBodyTemplate;
                if (ImGui.InputTextMultiline("##CustomTemplate", ref template, 4096, new Vector2(-1, 130f * scale)))
                {
                    channel.CustomBodyTemplate = template;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                TextWrappedColored(ColorMuted, "可用变量：{{event}} 事件名 | {{title}} 标题 | {{message}} 正文 | {{player}} 角色名 | {{time}} 时间 | {{urgent}} 是否紧急");
                if (ImGui.SmallButton("恢复默认 JSON 模板"))
                {
                    channel.CustomBodyTemplate = PushChannel.DefaultCustomTemplate;
                    changed = true;
                    shouldSaveImmediately = true;
                }

                break;
            }
        }

        return changed;
    }

    public static void DrawHowToGetCollapse(ChannelType type)
    {
        if (type == ChannelType.Custom)
        {
            return;
        }

        if (!ImGui.CollapsingHeader("点我看怎么获取？（3 步搞定）"))
        {
            return;
        }

        var indent = 12f * ImGuiHelpers.GlobalScale;
        ImGui.Indent(indent);
        switch (type)
        {
            case ChannelType.Bark:
                ImGui.TextWrapped("1. 在苹果 App Store 免费下载安装「Bark」（作者 Finb）。");
                ImGui.TextWrapped("2. 打开 Bark 允许通知权限，首页会显示你的专属推送地址（如 https://api.day.app/一串字符/）。");
                ImGui.TextWrapped("3. 点击首页地址右侧复制按钮，直接粘贴到上方即可使用，全程免费无需注册！");
                break;

            case ChannelType.Feishu:
                ImGui.TextWrapped("1. 打开飞书，建一个只有你自己的群，点击右上角「群设置」→「群机器人」→「添加机器人」→「自定义机器人」。");
                ImGui.TextWrapped("2. 取名（如莫古力传书），添加后复制 Webhook 地址粘贴到上方。");
                ImGui.TextWrapped("3. 安全设置勾选「自定义关键词」填“莫古力”（推荐，最省事），或勾选「签名校验」把密钥贴到上方密钥框。");
                break;

            case ChannelType.DingTalk:
                ImGui.TextWrapped("1. 打开钉钉，进入自己的单人群或亲友群，点开「群设置」→「机器人」→「添加机器人」→「自定义（Webhook）」。");
                ImGui.TextWrapped("2. 安全设置可勾选「自定义关键词」填入“莫古力”，或勾选「加签」并把 SEC 开头的密钥贴到上方。");
                ImGui.TextWrapped("3. 点击完成并复制 Webhook 链接，粘贴到上方地址栏即可。");
                break;

            case ChannelType.WeCom:
                ImGui.TextWrapped("1. 在企业微信电脑端进入一个群聊，点右上角「...」→「添加群机器人」→「新创建一个机器人」。");
                ImGui.TextWrapped("2. 输入名称并添加，复制生成的 Webhook 地址。");
                ImGui.TextWrapped("3. 粘贴到上方输入框即可直接推送，无需配置密钥。");
                break;

            case ChannelType.Ntfy:
                ImGui.TextWrapped("1. 在安卓应用商店/F-Droid/App Store 免费安装「ntfy」，打开 App 无需注册登录。");
                ImGui.TextWrapped("2. 在 App 中点右下角“+”订阅一个你自己想的随机主题名（例如 moogle_kaga_8931，越随机越私密）。");
                ImGui.TextWrapped("3. 在上方填入 https://ntfy.sh/你的主题名（或直接填主题名）即可收到免费推送！");
                break;

            case ChannelType.PushPlus:
                ImGui.TextWrapped("1. 微信扫码登录 pushplus.plus 官网并关注其推送公众号。");
                ImGui.TextWrapped("2. 登录后在“发送消息”或个人中心页面复制你的专属 Token。");
                ImGui.TextWrapped("3. 将 Token 粘贴到上方输入框，即可在微信里直接收到游戏提醒。");
                break;

            case ChannelType.Kook:
                ImGui.TextWrapped("1. 登录 KOOK 开发者中心（developer.kookapp.cn），新建一个应用并进入「机器人」页，复制机器人 Token 并通过邀请链接把机器人拉进你的服务器。");
                ImGui.TextWrapped("2. 在 KOOK 客户端设置中开启“开发者模式”，右键你想推送的文字频道，选择「复制 ID」。");
                ImGui.TextWrapped("3. 将频道 ID 和机器人 Token 分别填入上方即可（确认机器人对该频道有发言权限）。");
                break;

            case ChannelType.Discord:
                ImGui.TextWrapped("1. 打开 Discord，点击目标文字频道右侧的齿轮「编辑频道」→「整合」→「Webhook」。");
                ImGui.TextWrapped("2. 点击「新 Webhook」，取名（如莫古力传书）后点击「复制 Webhook 网址」。");
                ImGui.TextWrapped("3. 将网址粘贴到上方输入框即可直接向该频道发送通知。");
                break;

            case ChannelType.OneBot:
                ImGui.TextWrapped("1. 确保 QQ 机器人框架（NapCat / Lagrange / LLOneBot / AstrBot 对接端）已开启「HTTP 服务器（OneBot v11）」，默认端口通常为 3000。");
                ImGui.TextWrapped("2. 本机运行填 http://127.0.0.1:3000，云端服务器填 http://IP:端口；若设置了 Access Token 请填入上方 Token 框。");
                ImGui.TextWrapped("3. 选择“私聊 QQ”或“发送到 QQ 群”，填好目标 QQ 号或群号（机器人需已加好友或已入群）即可。");
                break;
        }
        ImGui.Unindent(indent);
    }
}
