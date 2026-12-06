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

        this.Size = new Vector2(680, 560);
        this.SizeCondition = ImGuiCond.FirstUseEver;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(560, 440),
            MaximumSize = new Vector2(1100, 900),
        };
    }

    public void OpenFromStart()
    {
        this.step = 1;
        this.draftChannel = Configuration.CreateDefaultChannel(ChannelType.Bark);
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
        ImGui.TextWrapped("欢迎使用「莫古力传书」！切屏看剧、挂机等排本或等雇员出货时，它可以免费把游戏消息推到你手机或 QQ 上。");
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "请先选择一个你最方便的免费接收方式：");
        ImGui.Spacing();

        this.DrawChannelOptionCard(
            ChannelType.Bark,
            "Bark（苹果手机 / Mac 强烈推荐）",
            "App Store 免费下载即用，无需注册账号，弹窗极快且自带声音提醒。");

        this.DrawChannelOptionCard(
            ChannelType.Feishu,
            "飞书机器人（安卓 / 电脑通用推荐）",
            "建一个单人飞书群添加机器人即可免费推送，手机电脑同时收到消息。");

        this.DrawChannelOptionCard(
            ChannelType.DingTalk,
            "钉钉机器人（安卓 / 通用推荐）",
            "适合平时就开着钉钉的玩家，建个单人群加机器人即可稳定接收。");

        this.DrawChannelOptionCard(
            ChannelType.WeCom,
            "企业微信机器人",
            "微信生态内接收，适合已有企业微信群的玩家。");

        this.DrawChannelOptionCard(
            ChannelType.OneBot,
            "QQ 机器人 OneBot（折腾党推荐）",
            "支持自己搭建的 NapCat / AstrBot 等 QQ 机器人直接给你发私聊或群消息。");

        ImGui.Spacing();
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
        var buttonHeight = ImGui.GetFrameHeight() * 1.45f;
        if (ImGui.Button($"{title}##WizardPick_{type}", new Vector2(-1, buttonHeight)))
        {
            this.draftChannel = Configuration.CreateDefaultChannel(type);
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
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorAccent, $"当前选择：{Configuration.GetChannelTypeDisplayName(this.draftChannel.Type)}");
        ImGui.Spacing();

        _ = ChannelUiHelper.DrawChannelCoreFields(this.draftChannel, out _);

        ImGui.Spacing();
        ChannelUiHelper.DrawHowToGetCollapse(this.draftChannel.Type);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (ChannelUiHelper.ScaledButton("上一步", 100f))
        {
            this.step = 1;
        }

        ImGui.SameLine();
        if (ChannelUiHelper.ScaledButton("下一步：测试推送", 150f))
        {
            lock (this.testLock)
            {
                this.lastTestResult = null;
            }
            this.step = 3;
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
            ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "提示：默认开启了“排本确认弹窗”、“悄悄话”和“雇员出货”提醒，且仅在你切出游戏窗口时才会推送，平时挂机不打扰。");
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (ChannelUiHelper.ScaledButton("上一步修改", 110f))
        {
            this.step = 2;
        }

        ImGui.SameLine();
        var finishLabel = result?.Success == true ? "完成并开始使用" : "保存并完成向导";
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
        lock (this.config)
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
