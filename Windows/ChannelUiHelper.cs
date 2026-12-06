using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace MooglePush.Windows;

/// <summary>
/// 新手向导与主配置窗口共用的渠道表单及教程渲染助手。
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
    /// 绘制渠道核心配置项。返回值表示字段值是否有改动（用于外部持久化）。
    /// </summary>
    public static bool DrawChannelCoreFields(PushChannel channel, out bool shouldSaveImmediately)
    {
        var changed = false;
        shouldSaveImmediately = false;
        var scale = ImGuiHelpers.GlobalScale;

        switch (channel.Type)
        {
            case ChannelType.Bark:
            {
                ImGui.TextWrapped("Bark 推送链接或专属 Key");
                var url = channel.Url;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##BarkUrl", ref url, 512))
                {
                    channel.Url = url;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                TextWrappedColored(ColorMuted, "提示：直接粘贴 App 里的完整链接（如 https://api.day.app/xxxx），或只填后面那串 Key 均可。");
                break;
            }

            case ChannelType.Feishu:
            {
                ImGui.TextWrapped("飞书机器人 Webhook 地址");
                var url = channel.Url;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##FeishuUrl", ref url, 512))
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
                if (ImGui.InputText("##FeishuSecret", ref secret, 256))
                {
                    channel.Secret = secret;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                TextWrappedColored(ColorMuted, "提示：如果飞书机器人安全设置选了“自定义关键词”，请加上“莫古力”三个字，否则无需填写密钥。");
                break;
            }

            case ChannelType.DingTalk:
            {
                ImGui.TextWrapped("钉钉机器人 Webhook 地址");
                var url = channel.Url;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##DingTalkUrl", ref url, 512))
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
                if (ImGui.InputText("##DingTalkSecret", ref secret, 256))
                {
                    channel.Secret = secret;
                    changed = true;
                }

                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    shouldSaveImmediately = true;
                }

                TextWrappedColored(ColorMuted, "提示：如果钉钉安全设置选了“自定义关键词”，请填入“莫古力”，即可留空加签密钥。");
                break;
            }

            case ChannelType.WeCom:
            {
                ImGui.TextWrapped("企业微信机器人 Webhook 地址");
                var url = channel.Url;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##WeComUrl", ref url, 512))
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
                if (ImGui.InputText("##OneBotSecret", ref secret, 256))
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
                if (ImGui.InputText("##CustomUrl", ref url, 512))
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
                ImGui.TextWrapped("自定义 JSON 请求体模板");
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

                TextWrappedColored(ColorMuted, "可用变量：{{event}} 事件名 | {{title}} 标题 | {{message}} 正文 | {{player}} 角色名 | {{time}} 时间");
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
                ImGui.TextWrapped("2. 打开 Bark 允许通知权限，首页直接会显示你的专属推送地址（如 https://api.day.app/一串字符/）。");
                ImGui.TextWrapped("3. 点击首页地址右侧的复制按钮，粘贴到上方输入框即可使用，全程免费无需注册！");
                break;

            case ChannelType.Feishu:
                ImGui.TextWrapped("1. 打开飞书手机版或电脑版，建一个只有你自己的群（或者在现有群里操作），点击右上角「群设置」→「群机器人」→「添加机器人」→「自定义机器人」。");
                ImGui.TextWrapped("2. 取个名字（如莫古力传书），点击「添加」后复制生成的 Webhook 地址粘贴到上方。");
                ImGui.TextWrapped("3. 在安全设置中勾选「自定义关键词」填入“莫古力”，或勾选「签名校验」并把密钥填到上方密钥框。");
                break;

            case ChannelType.DingTalk:
                ImGui.TextWrapped("1. 打开钉钉电脑版或手机版，进入自己的单人群或亲友群，点开「群设置」→「机器人」→「添加机器人」→「自定义（通过 Webhook 接入）」。");
                ImGui.TextWrapped("2. 安全设置建议勾选「加签」，把以 SEC 开头的密钥复制到上方“加签密钥”框（或者勾选「自定义关键词」填入“莫古力”）。");
                ImGui.TextWrapped("3. 点击完成并复制 Webhook 链接，粘贴到上方地址栏即可。");
                break;

            case ChannelType.WeCom:
                ImGui.TextWrapped("1. 在企业微信电脑端进入一个群聊，右键群聊或点右上角「...」→「添加群机器人」→「新创建一个机器人」。");
                ImGui.TextWrapped("2. 输入机器人名称并点击「添加」，随后会得到一个 Webhook 地址。");
                ImGui.TextWrapped("3. 点击复制地址并粘贴到上方输入框，无需额外配置密钥即可直接推送。");
                break;

            case ChannelType.OneBot:
                ImGui.TextWrapped("1. 确保你的 QQ 机器人框架（如 NapCat / Lagrange / LLOneBot / AstrBot 对接端）已开启「HTTP 服务器（OneBot v11）」，默认端口通常为 3000。");
                ImGui.TextWrapped("2. 本机运行填 http://127.0.0.1:3000，云端服务器请填 http://服务器IP:端口；若框架配置了 Access Token，请填入上方 Token 框。");
                ImGui.TextWrapped("3. 选择“私聊 QQ”或“发送到 QQ 群”，再填上你的 QQ 号或目标群号（必须是机器人已加好友或已入群的账号）即可。");
                break;
        }
        ImGui.Unindent(indent);
    }
}
