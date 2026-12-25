using System;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using MooglePush.Services;

namespace MooglePush.Windows;

/// <summary>
/// 首次启动 3 步新手向导：让小白玩家 1 分钟完成配置并测试通过。
/// </summary>
public sealed class WizardWindow : Window
{
    private readonly Configuration config;
    private readonly WebhookDispatcher dispatcher;
    private readonly EventMonitor eventMonitor;
    private readonly Action openConfigWindow;

    private int step = 1;
    private PushChannel draftChannel = Configuration.CreateDefaultChannel(ChannelType.Bark);
    private string? step2ValidationError;

    private readonly object testLock = new();
    private bool isTesting;
    private PushLogEntry? lastTestResult;

    public WizardWindow(
        Configuration config,
        WebhookDispatcher dispatcher,
        EventMonitor eventMonitor,
        Action openConfigWindow)
        : base("莫古力传书（MooglePush）- 1 分钟新手向导###MooglePushWizard")
    {
        this.config = config;
        this.dispatcher = dispatcher;
        this.eventMonitor = eventMonitor;
        this.openConfigWindow = openConfigWindow;

        this.Size = new Vector2(700, 600);
        this.SizeCondition = ImGuiCond.FirstUseEver;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(560, 460),
            MaximumSize = new Vector2(1150, 920),
        };
    }

    public void OpenFromStart()
    {
        this.step = 1;
        this.draftChannel = Configuration.CreateDefaultChannel(ChannelType.Bark);
        this.step2ValidationError = null;
        lock (this.testLock)
        {
            this.isTesting = false;
            this.lastTestResult = null;
        }
        this.IsOpen = true;
    }

    public override void Draw()
    {
        this.DrawStepHeader();
        ImGui.Separator();
        ImGui.Spacing();

        switch (this.step)
        {
            case 1:
                this.DrawStep1ChooseChannel();
                break;
            case 2:
                this.DrawStep2FillInfo();
                break;
            case 3:
                this.DrawStep3TestAndFinish();
                break;
        }
    }

    private void DrawStepHeader()
    {
        var steps = new[] { "第 1 步：选择推送方式", "第 2 步：填写接收信息", "第 3 步：测试并启用" };
        for (var i = 0; i < steps.Length; i++)
        {
            var stepNumber = i + 1;
            var color = stepNumber == this.step
                ? ChannelUiHelper.ColorAccent
                : (stepNumber < this.step ? ChannelUiHelper.ColorSuccess : ChannelUiHelper.ColorMuted);
            ImGui.TextColored(color, steps[i]);
            if (i < steps.Length - 1)
            {
                ImGui.SameLine();
                ImGui.TextColored(ChannelUiHelper.ColorMuted, " > ");
                ImGui.SameLine();
            }
        }
    }

    private void DrawStep1ChooseChannel()
    {
        var footerHeight = ImGui.GetFrameHeight() * 2.4f;
        if (ImGui.BeginChild("WizardStep1Scroll", new Vector2(0, -footerHeight), false))
        {
            ImGui.TextWrapped("欢迎使用「莫古力传书」！切屏看剧、挂机等排本、等招募满员或等雇员出货时，它可以免费把游戏消息推到你手机或聊天软件上。");
            ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "请先选择一个你最方便的免费接收方式（后续还可以随时添加多个渠道并按事件分流）：");
            ImGui.Spacing();

            this.DrawChannelOptionCard(
                ChannelType.Bark,
                "Bark（苹果 iPhone / iPad / Mac 强烈推荐）",
                "App Store 免费下载即用，无需注册账号，支持排本突破专注模式与持续响铃。");

            this.DrawChannelOptionCard(
                ChannelType.Feishu,
                "飞书机器人（安卓 / 电脑通用推荐）",
                "建一个单人飞书群添加机器人即可免费推送，手机电脑同时收到消息。");

            this.DrawChannelOptionCard(
                ChannelType.DingTalk,
                "钉钉机器人（安卓 / 通用推荐）",
                "适合平时就开着钉钉的玩家，建个单人群加机器人即可稳定接收。");

            this.DrawChannelOptionCard(
                ChannelType.Ntfy,
                "ntfy（安卓免注册开源推荐）",
                "类似安卓版 Bark：装好 App 订阅一个自定义主题名就能收通知，无需注册账号或建群。");

            this.DrawChannelOptionCard(
                ChannelType.PushPlus,
                "PushPlus（微信直接接收）",
                "微信扫码获取 Token，直接通过微信服务号接收提醒，无需额外装其他软件。");

            this.DrawChannelOptionCard(
                ChannelType.WeCom,
                "企业微信机器人",
                "微信生态内接收，适合已有企业微信群的玩家。");

            this.DrawChannelOptionCard(
                ChannelType.Kook,
                "KOOK 开黑啦机器人（固定队 / 狩猎群推荐）",
                "支持将招募、狩猎或副本战报直接推送到 KOOK 文字频道。");

            this.DrawChannelOptionCard(
                ChannelType.Discord,
                "Discord Webhook（开黑语音群推荐）",
                "复制频道 Webhook 网址即可推送到 Discord 频道。");

            this.DrawChannelOptionCard(
                ChannelType.OneBot,
                "QQ 机器人 OneBot（折腾党推荐）",
                "支持自己搭建的 NapCat / AstrBot 等 QQ 机器人直接发私聊或群消息。");
        }
        ImGui.EndChild();

        ImGui.Separator();
        ImGui.Spacing();

        if (ChannelUiHelper.ScaledButton("跳过向导，直接进入主设置"))
        {
            this.config.HasCompletedWizard = true;
            this.config.Save();
            this.IsOpen = false;
            this.openConfigWindow();
        }
    }

    private void DrawChannelOptionCard(ChannelType type, string title, string subtitle)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var buttonHeight = ImGui.GetFrameHeight() * 1.4f;
        if (ImGui.Button($"{title}##WizardPick_{type}", new Vector2(-1, buttonHeight)))
        {
            this.draftChannel = Configuration.CreateDefaultChannel(type);
            this.step2ValidationError = null;
            lock (this.testLock)
            {
                this.lastTestResult = null;
            }
            this.step = 2;
        }

        var indent = 8f * scale;
        ImGui.Indent(indent);
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, subtitle);
        ImGui.Unindent(indent);
        ImGui.Spacing();
    }

    private void DrawStep2FillInfo()
    {
        var footerHeight = ImGui.GetFrameHeight() * 2.4f;
        if (ImGui.BeginChild("WizardStep2Scroll", new Vector2(0, -footerHeight), false))
        {
            ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorAccent, $"当前选择：{Configuration.GetChannelTypeDisplayName(this.draftChannel.Type)}");

            var maskSensitive = this.config.MaskSensitiveFields;
            if (ImGui.Checkbox("隐藏链接与密钥（直播 / 截图防泄露）##WizardMask", ref maskSensitive))
            {
                this.config.MaskSensitiveFields = maskSensitive;
                this.config.Save();
            }

            ImGui.Spacing();

            if (ChannelUiHelper.DrawChannelCoreFields(this.draftChannel, this.config.MaskSensitiveFields, out _))
            {
                this.step2ValidationError = null;
            }

            if (!string.IsNullOrEmpty(this.step2ValidationError))
            {
                ImGui.Spacing();
                ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorError, this.step2ValidationError);
            }

            ImGui.Spacing();
            ChannelUiHelper.DrawHowToGetCollapse(this.draftChannel.Type);
        }
        ImGui.EndChild();

        ImGui.Separator();
        ImGui.Spacing();

        if (ChannelUiHelper.ScaledButton("上一步", 100f))
        {
            this.step = 1;
        }

        ImGui.SameLine();
        if (ChannelUiHelper.ScaledButton("下一步：测试推送", 150f))
        {
            var err = ChannelUiHelper.ValidateChannelQuick(this.draftChannel);
            if (err != null)
            {
                this.step2ValidationError = err;
            }
            else
            {
                this.step2ValidationError = null;
                lock (this.testLock)
                {
                    this.lastTestResult = null;
                }
                this.step = 3;
            }
        }
    }

    private void DrawStep3TestAndFinish()
    {
        ImGui.TextWrapped("最后一步！点击下面按钮发送一条测试消息，确认手机或聊天软件能顺利收到通知。");
        ImGui.Spacing();

        bool currentlyTesting;
        PushLogEntry? result;
        lock (this.testLock)
        {
            currentlyTesting = this.isTesting;
            result = this.lastTestResult;
        }

        ImGui.BeginDisabled(currentlyTesting);
        var testBtnHeight = ImGui.GetFrameHeight() * 1.65f;
        if (ImGui.Button(currentlyTesting ? "正在发送测试消息..." : "发送测试消息", new Vector2(-1, testBtnHeight)))
        {
            this.RunWizardTest();
        }
        ImGui.EndDisabled();

        ImGui.Spacing();
        if (result != null)
        {
            if (result.Success)
            {
                ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorSuccess, "测试成功！库啵～请看看你的手机或聊天窗口是否已经收到提醒！");
            }
            else
            {
                ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorError, $"测试未通过：{result.Detail}");
                ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "可点击下方“上一步修改”检查并修改填写的地址或密钥。");
            }
        }
        else
        {
            ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "提示：默认开启了“排本确认弹窗”、“悄悄话”和“雇员出货（自动合并防漏单）”提醒，且仅在你切出游戏窗口时推送，平时打本看屏不打扰。");
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (ChannelUiHelper.ScaledButton("上一步修改", 110f))
        {
            this.step = 2;
        }

        ImGui.SameLine();
        var hasExistingChannels = this.config.Channels.Count > 0;
        var finishLabel = result?.Success == true
            ? (hasExistingChannels ? "添加此渠道并完成" : "完成并开始使用")
            : (hasExistingChannels ? "保存新增渠道" : "保存并完成向导");
        if (ChannelUiHelper.ScaledButton(finishLabel, 160f))
        {
            this.FinishWizard();
        }
    }

    private void RunWizardTest()
    {
        lock (this.testLock)
        {
            if (this.isTesting)
            {
                return;
            }
            this.isTesting = true;
            this.lastTestResult = null;
        }

        var snapshot = this.draftChannel.Clone();
        var playerName = this.eventMonitor.GetCurrentPlayerName();

        _ = Task.Run(async () =>
        {
            var entry = await this.dispatcher.SendTestAsync(snapshot, playerName).ConfigureAwait(false);
            lock (this.testLock)
            {
                this.lastTestResult = entry;
                this.isTesting = false;
            }
        });
    }

    private void FinishWizard()
    {
        lock (this.config.SyncRoot)
        {
            if (!string.IsNullOrWhiteSpace(this.draftChannel.Url))
            {
                this.draftChannel.Enabled = true;
                this.config.Channels.Add(this.draftChannel.Clone());
            }

            this.config.HasCompletedWizard = true;
        }

        this.config.Save();
        this.IsOpen = false;
        this.openConfigWindow();
    }
}
