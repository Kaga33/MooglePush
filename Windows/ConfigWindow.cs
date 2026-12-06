using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using MooglePush.Services;

namespace MooglePush.Windows;

/// <summary>
/// 主配置窗口：5 个清晰 Tab 页（常规设置、事件监听、推送渠道、推送日志、帮助与排查）。
/// </summary>
public sealed class ConfigWindow : Window
{
    private readonly Configuration config;
    private readonly WebhookDispatcher dispatcher;
    private readonly EventMonitor eventMonitor;
    private readonly Action reopenWizard;

    private Guid? selectedChannelId;
    private Guid? pendingDeleteChannelId;

    private readonly object channelTestLock = new();
    private readonly Dictionary<Guid, bool> testingChannels = new();
    private readonly Dictionary<Guid, PushLogEntry> channelTestResults = new();

    public ConfigWindow(
        Configuration config,
        WebhookDispatcher dispatcher,
        EventMonitor eventMonitor,
        Action reopenWizard)
        : base("莫古力传书（MooglePush）###MooglePushConfig")
    {
        this.config = config;
        this.dispatcher = dispatcher;
        this.eventMonitor = eventMonitor;
        this.reopenWizard = reopenWizard;

        this.Size = new Vector2(840, 580);
        this.SizeCondition = ImGuiCond.FirstUseEver;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(660, 460),
            MaximumSize = new Vector2(1400, 1000),
        };
    }

    public override void Draw()
    {
        if (!ImGui.BeginTabBar("MooglePushMainTabs", ImGuiTabBarFlags.None))
        {
            return;
        }

        if (ImGui.BeginTabItem("常规设置"))
        {
            this.DrawGeneralTab();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("事件监听"))
        {
            this.DrawEventsTab();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("推送渠道"))
        {
            this.DrawChannelsTab();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("推送日志"))
        {
            this.DrawLogsTab();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("帮助与排查"))
        {
            this.DrawHelpTab();
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    private void DrawGeneralTab()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var indent = 24f * scale;

        ImGui.Spacing();

        var enabled = this.config.Enabled;
        if (ImGui.Checkbox("启用「莫古力传书」总开关", ref enabled))
        {
            this.config.Enabled = enabled;
            this.config.Save();
        }

        ImGui.SameLine();
        ImGui.TextColored(
            this.config.Enabled ? ChannelUiHelper.ColorSuccess : ChannelUiHelper.ColorWarning,
            this.config.Enabled ? "（正在监听游戏事件）" : "（已暂停推送）");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        var onlyBg = this.config.OnlyWhenGameInBackground;
        if (ImGui.Checkbox("仅当游戏窗口在后台时推送（强烈推荐开启）", ref onlyBg))
        {
            this.config.OnlyWhenGameInBackground = onlyBg;
            this.config.Save();
        }

        ImGui.Indent(indent);
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "开启后，当你正在游戏里看着屏幕时不会打扰你；只有切出去看网页/看剧/切到后台时才会推送到手机。");
        ImGui.Unindent(indent);

        ImGui.Spacing();
        ImGui.TextWrapped("同类型消息防刷屏冷却时间（秒）");
        var cooldown = this.config.GlobalCooldownSeconds;
        ImGui.SetNextItemWidth(Math.Min(300f * scale, ImGui.GetContentRegionAvail().X));
        if (ImGui.SliderInt("##GlobalCooldown", ref cooldown, 1, 60, "%d 秒"))
        {
            this.config.GlobalCooldownSeconds = cooldown;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.config.Save();
        }

        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "说明：悄悄话、关键词、雇员与死亡消息分别按此间隔防抖；排本弹窗仅在弹出瞬间提醒一次。");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextUnformatted("快速配置");
        if (ChannelUiHelper.ScaledButton("重新打开 3 步新手向导", 200f, 1.3f))
        {
            this.reopenWizard();
        }

        ImGui.Spacing();
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "想新增一个手机或机器人渠道？也可以直接在上方「推送渠道」页添加。");
    }

    private void DrawEventsTab()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var indent = 24f * scale;

        if (!ImGui.BeginChild("EventsScrollRegion", new Vector2(0, -1), false))
        {
            ImGui.EndChild();
            return;
        }

        ImGui.Spacing();
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "勾选你希望推送到手机/聊天软件的游戏事件（所有事件均仅使用卫月官方安全接口）：");
        ImGui.Spacing();

        var notifyDutyPop = this.config.NotifyDutyPop;
        if (ImGui.Checkbox("排本确认弹窗提醒（Duty Pop）", ref notifyDutyPop))
        {
            this.config.NotifyDutyPop = notifyDutyPop;
            this.config.Save();
        }
        ImGui.Indent(indent);
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "当任务搜索器弹出“是否参加副本”确认框时立即推送，每次弹窗只提醒一次。");
        ImGui.Unindent(indent);

        ImGui.Spacing();
        var notifyWhisper = this.config.NotifyWhisper;
        if (ImGui.Checkbox("收到悄悄话提醒", ref notifyWhisper))
        {
            this.config.NotifyWhisper = notifyWhisper;
            this.config.Save();
        }
        ImGui.Indent(indent);
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "有其他玩家给你发私聊时，把发送人和内容推送给你。");
        ImGui.Unindent(indent);

        ImGui.Spacing();
        var notifyRetainer = this.config.NotifyRetainerSale;
        if (ImGui.Checkbox("雇员市场出货提醒", ref notifyRetainer))
        {
            this.config.NotifyRetainerSale = notifyRetainer;
            this.config.Save();
        }
        ImGui.Indent(indent);
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "当聊天框出现国服雇员成功售出物品的系统消息时立即通知你。");
        ImGui.Unindent(indent);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        var notifyKeywords = this.config.NotifyKeywords;
        if (ImGui.Checkbox("聊天关键词提醒", ref notifyKeywords))
        {
            this.config.NotifyKeywords = notifyKeywords;
            this.config.Save();
        }

        ImGui.Indent(indent);
        ImGui.BeginDisabled(!this.config.NotifyKeywords);
        ImGui.TextWrapped("关键词列表（多个关键词请用英文或中文逗号隔开，例如：招募,极神,老板,开团）");
        var keywords = this.config.KeywordList;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##KeywordList", ref keywords, 512))
        {
            this.config.KeywordList = keywords;
        }
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.config.Save();
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("监听基础频道：");
        if (ImGui.BeginTable("KeywordBaseChannelsTable", 4, ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var kwWhisper = this.config.KeywordChannelWhisper;
            if (ImGui.Checkbox("悄悄话##KwWhisper", ref kwWhisper))
            {
                this.config.KeywordChannelWhisper = kwWhisper;
                this.config.Save();
            }

            ImGui.TableNextColumn();
            var kwFc = this.config.KeywordChannelFreeCompany;
            if (ImGui.Checkbox("部队##KwFc", ref kwFc))
            {
                this.config.KeywordChannelFreeCompany = kwFc;
                this.config.Save();
            }

            ImGui.TableNextColumn();
            var kwParty = this.config.KeywordChannelParty;
            if (ImGui.Checkbox("小队##KwParty", ref kwParty))
            {
                this.config.KeywordChannelParty = kwParty;
                this.config.Save();
            }

            ImGui.TableNextColumn();
            var kwLs = this.config.KeywordChannelLinkshell;
            if (ImGui.Checkbox("本服通讯贝##KwLs", ref kwLs))
            {
                this.config.KeywordChannelLinkshell = kwLs;
                this.config.Save();
            }

            ImGui.EndTable();
        }

        ImGui.Spacing();
        var allCrossLs = this.config.AreAllCrossLinkshellsEnabled();
        if (ImGui.Checkbox("跨服通讯贝（全选 / 全不选）##KwCrossAll", ref allCrossLs))
        {
            this.config.SetAllCrossLinkshells(allCrossLs);
            this.config.Save();
        }

        ImGui.Indent(indent * 0.75f);
        if (ImGui.BeginTable("KeywordCrossLsTable", 4, ImGuiTableFlags.SizingStretchSame))
        {
            for (var i = 0; i < Configuration.CrossLinkshellCount; i++)
            {
                if (i % 4 == 0)
                {
                    ImGui.TableNextRow();
                }

                ImGui.TableNextColumn();
                var slotEnabled = this.config.IsCrossLinkshellEnabled(i);
                if (ImGui.Checkbox($"跨贝 {i + 1}##KwCrossSlot_{i}", ref slotEnabled))
                {
                    this.config.KeywordCrossLinkshellSlots[i] = slotEnabled;
                    this.config.Save();
                }
            }
            ImGui.EndTable();
        }
        ImGui.Unindent(indent * 0.75f);

        ImGui.EndDisabled();
        ImGui.Unindent(indent);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        var notifyDutyState = this.config.NotifyDutyState;
        if (ImGui.Checkbox("副本状态变更提醒（默认关闭，按需开启）", ref notifyDutyState))
        {
            this.config.NotifyDutyState = notifyDutyState;
            this.config.Save();
        }

        ImGui.Indent(indent);
        ImGui.BeginDisabled(!this.config.NotifyDutyState);

        if (ImGui.BeginTable("DutyBasicEventsTable", 3, ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var dutyStart = this.config.NotifyDutyStarted;
            if (ImGui.Checkbox("副本正式开打##DutyStart", ref dutyStart))
            {
                this.config.NotifyDutyStarted = dutyStart;
                this.config.Save();
            }

            ImGui.TableNextColumn();
            var dutyComplete = this.config.NotifyDutyCompleted;
            if (ImGui.Checkbox("副本通关##DutyDone", ref dutyComplete))
            {
                this.config.NotifyDutyCompleted = dutyComplete;
                this.config.Save();
            }

            ImGui.TableNextColumn();
            var dutyWipe = this.config.NotifyDutyWiped;
            if (ImGui.Checkbox("全员团灭##DutyWipe", ref dutyWipe))
            {
                this.config.NotifyDutyWiped = dutyWipe;
                this.config.Save();
            }

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var dutyCountdown = this.config.NotifyDutyCountdown;
            if (ImGui.Checkbox("战斗倒计时提醒##DutyCountdown", ref dutyCountdown))
            {
                this.config.NotifyDutyCountdown = dutyCountdown;
                this.config.Save();
            }

            ImGui.TableNextColumn();
            var dutyReady = this.config.NotifyDutyReadyCheck;
            if (ImGui.Checkbox("准备确认提醒##DutyReadyCheck", ref dutyReady))
            {
                this.config.NotifyDutyReadyCheck = dutyReady;
                this.config.Save();
            }

            ImGui.TableNextColumn();
            ImGui.EndTable();
        }

        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "每次倒计时仅推送一次；准备确认发起时立即通知。");
        ImGui.Spacing();

        var dutyDeath = this.config.NotifyDutyDeath;
        if (ImGui.Checkbox("队员死亡提醒##DutyDeath", ref dutyDeath))
        {
            this.config.NotifyDutyDeath = dutyDeath;
            this.config.Save();
        }

        ImGui.Indent(indent * 0.75f);
        ImGui.BeginDisabled(!this.config.NotifyDutyDeath);
        var onlyHighEnd = this.config.NotifyDutyDeathOnlyHighEnd;
        if (ImGui.Checkbox("仅在高难副本内推送死亡提醒##DutyDeathHighEnd", ref onlyHighEnd))
        {
            this.config.NotifyDutyDeathOnlyHighEnd = onlyHighEnd;
            this.config.Save();
        }
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "通过官方副本数据自动识别高难任务（极神/零式/绝境战/幻巧/异闻/灭暗黑之云），且仅匹配小队成员或自己，避免刷屏。");
        ImGui.EndDisabled();
        ImGui.Unindent(indent * 0.75f);

        ImGui.EndDisabled();
        ImGui.Unindent(indent);

        ImGui.EndChild();
    }

    private void DrawChannelsTab()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var style = ImGui.GetStyle();
        ImGui.Spacing();

        if (ChannelUiHelper.ScaledButton("+ 新增推送渠道", 130f, 1.2f))
        {
            var newChannel = Configuration.CreateDefaultChannel(ChannelType.Bark);
            lock (this.config)
            {
                this.config.Channels.Add(newChannel);
            }
            this.selectedChannelId = newChannel.Id;
            this.pendingDeleteChannelId = null;
            this.config.Save();
        }

        ImGui.SameLine();
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, $"当前共有 {this.config.Channels.Count} 个推送渠道（可同时启用多个）。");
        ImGui.Spacing();

        if (this.config.Channels.Count == 0)
        {
            ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorWarning, "还没有配置任何推送渠道。点击左上角“+ 新增推送渠道”，或者在常规设置里点开新手向导吧！");
            return;
        }

        PushChannel? selectedChannel = null;
        foreach (var ch in this.config.Channels)
        {
            if (this.selectedChannelId == ch.Id)
            {
                selectedChannel = ch;
                break;
            }
        }
        if (selectedChannel == null)
        {
            selectedChannel = this.config.Channels[0];
            this.selectedChannelId = selectedChannel.Id;
        }

        var availWidth = ImGui.GetContentRegionAvail().X;
        var leftPaneWidth = Math.Clamp(availWidth * 0.36f, 220f * scale, 360f * scale);

        if (ImGui.BeginChild("ChannelListPane", new Vector2(leftPaneWidth, -1), true))
        {
            var testBtnWidth = ImGui.CalcTextSize("测试中").X + style.FramePadding.X * 2f + 4f * scale;

            for (var i = 0; i < this.config.Channels.Count; i++)
            {
                var ch = this.config.Channels[i];
                ImGui.PushID(ch.Id.ToString());

                var enabled = ch.Enabled;
                if (ImGui.Checkbox("##Enabled", ref enabled))
                {
                    ch.Enabled = enabled;
                    this.config.Save();
                }

                ImGui.SameLine();
                var label = $"{(string.IsNullOrWhiteSpace(ch.Name) ? "未命名渠道" : ch.Name)} [{Configuration.GetChannelShortName(ch.Type)}]";
                var isSelected = this.selectedChannelId == ch.Id;
                var selectableWidth = Math.Max(60f * scale, ImGui.GetContentRegionAvail().X - testBtnWidth - style.ItemSpacing.X);
                if (ImGui.Selectable(label, isSelected, ImGuiSelectableFlags.None, new Vector2(selectableWidth, 0)))
                {
                    this.selectedChannelId = ch.Id;
                    this.pendingDeleteChannelId = null;
                }

                ImGui.SameLine();
                bool isBusy;
                lock (this.channelTestLock)
                {
                    isBusy = this.testingChannels.TryGetValue(ch.Id, out var busy) && busy;
                }

                ImGui.BeginDisabled(isBusy);
                if (ImGui.SmallButton(isBusy ? "测试中" : "测试"))
                {
                    this.selectedChannelId = ch.Id;
                    this.TriggerChannelTest(ch);
                }
                ImGui.EndDisabled();

                ImGui.PopID();
            }
        }
        ImGui.EndChild();

        ImGui.SameLine();

        if (ImGui.BeginChild("ChannelDetailPane", new Vector2(0, -1), true))
        {
            this.DrawSelectedChannelEditor(selectedChannel);
        }
        ImGui.EndChild();
    }

    private void DrawSelectedChannelEditor(PushChannel channel)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var style = ImGui.GetStyle();

        ImGui.TextUnformatted("渠道名称（方便自己区分）");
        var enableLabelWidth = ImGui.CalcTextSize("启用此渠道").X + ImGui.GetFrameHeight() + style.ItemSpacing.X * 3f + 8f * scale;
        var nameInputWidth = Math.Max(140f * scale, ImGui.GetContentRegionAvail().X - enableLabelWidth);

        var name = channel.Name;
        ImGui.SetNextItemWidth(nameInputWidth);
        if (ImGui.InputText("##ChannelName", ref name, 64))
        {
            channel.Name = name;
        }
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.config.Save();
        }

        ImGui.SameLine();
        var enabled = channel.Enabled;
        if (ImGui.Checkbox("启用此渠道##DetailEnabled", ref enabled))
        {
            channel.Enabled = enabled;
            this.config.Save();
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("推送平台类型");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##ChannelTypeCombo", Configuration.GetChannelTypeDisplayName(channel.Type)))
        {
            foreach (ChannelType typeOption in Enum.GetValues(typeof(ChannelType)))
            {
                var isCurrent = channel.Type == typeOption;
                if (ImGui.Selectable(Configuration.GetChannelTypeDisplayName(typeOption), isCurrent))
                {
                    channel.Type = typeOption;
                    if (typeOption == ChannelType.OneBot && string.IsNullOrWhiteSpace(channel.Url))
                    {
                        channel.Url = "http://127.0.0.1:3000";
                    }
                    this.config.Save();
                }

                if (isCurrent)
                {
                    ImGui.SetItemDefaultFocus();
                }
            }
            ImGui.EndCombo();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        _ = ChannelUiHelper.DrawChannelCoreFields(channel, out var shouldSave);
        if (shouldSave)
        {
            this.config.Save();
        }

        ImGui.Spacing();
        ChannelUiHelper.DrawHowToGetCollapse(channel.Type);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        bool isTesting;
        PushLogEntry? testResult;
        lock (this.channelTestLock)
        {
            isTesting = this.testingChannels.TryGetValue(channel.Id, out var busy) && busy;
            this.channelTestResults.TryGetValue(channel.Id, out testResult);
        }

        ImGui.BeginDisabled(isTesting);
        if (ChannelUiHelper.ScaledButton(isTesting ? "正在发送测试推送..." : "测试推送", 120f, 1.25f))
        {
            this.config.Save();
            this.TriggerChannelTest(channel);
        }
        ImGui.EndDisabled();

        ImGui.SameLine();
        if (this.pendingDeleteChannelId == channel.Id)
        {
            if (ChannelUiHelper.ScaledButton("确认删除", 90f, 1.25f))
            {
                lock (this.config)
                {
                    this.config.Channels.Remove(channel);
                }
                this.pendingDeleteChannelId = null;
                this.selectedChannelId = null;
                this.config.Save();
                return;
            }

            ImGui.SameLine();
            if (ChannelUiHelper.ScaledButton("取消", 65f, 1.25f))
            {
                this.pendingDeleteChannelId = null;
            }
        }
        else
        {
            if (ChannelUiHelper.ScaledButton("删除此渠道", 100f, 1.25f))
            {
                this.pendingDeleteChannelId = channel.Id;
            }
        }

        if (testResult != null)
        {
            ImGui.Spacing();
            if (testResult.Success)
            {
                ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorSuccess, $"测试结果：{testResult.Detail}（{testResult.Time:HH:mm:ss}）");
            }
            else
            {
                ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorError, $"测试结果：{testResult.Detail}");
            }
        }
    }

    private void TriggerChannelTest(PushChannel channel)
    {
        var channelId = channel.Id;
        lock (this.channelTestLock)
        {
            if (this.testingChannels.TryGetValue(channelId, out var busy) && busy)
            {
                return;
            }
            this.testingChannels[channelId] = true;
        }

        var snapshot = channel.Clone();
        var playerName = this.eventMonitor.GetCurrentPlayerName();

        _ = Task.Run(async () =>
        {
            var entry = await this.dispatcher.SendTestAsync(snapshot, playerName).ConfigureAwait(false);
            lock (this.channelTestLock)
            {
                this.testingChannels[channelId] = false;
                this.channelTestResults[channelId] = entry;
            }
        });
    }

    private void DrawLogsTab()
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.Spacing();
        var logs = this.dispatcher.GetLogsSnapshot();

        ImGui.TextUnformatted($"最近推送记录（最多保留 20 条，当前 {logs.Count} 条）");
        ImGui.SameLine();
        if (ImGui.SmallButton("清空日志"))
        {
            this.dispatcher.ClearLogs();
            logs.Clear();
        }

        ImGui.Spacing();

        if (logs.Count == 0)
        {
            ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "暂无推送记录。你可以点击「推送渠道」里的“测试推送”试试看！");
            return;
        }

        const ImGuiTableFlags tableFlags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.Resizable;
        if (ImGui.BeginTable("PushLogsTable", 5, tableFlags, new Vector2(0, -1)))
        {
            ImGui.TableSetupColumn("时间", ImGuiTableColumnFlags.WidthFixed, 84f * scale);
            ImGui.TableSetupColumn("事件", ImGuiTableColumnFlags.WidthFixed, 102f * scale);
            ImGui.TableSetupColumn("渠道", ImGuiTableColumnFlags.WidthFixed, 136f * scale);
            ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthFixed, 60f * scale);
            ImGui.TableSetupColumn("详情与排查建议", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();

            foreach (var log in logs)
            {
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(log.Time.ToString("HH:mm:ss"));

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(log.EventName);

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(log.ChannelName);

                ImGui.TableNextColumn();
                ImGui.TextColored(
                    log.Success ? ChannelUiHelper.ColorSuccess : ChannelUiHelper.ColorError,
                    log.Success ? "成功" : "失败");

                ImGui.TableNextColumn();
                ImGui.TextWrapped(log.Detail);
            }

            ImGui.EndTable();
        }
    }

    private void DrawHelpTab()
    {
        var indent = 12f * ImGuiHelpers.GlobalScale;
        ImGui.Spacing();

        if (ImGui.CollapsingHeader("1. 这么多免费渠道我该选哪一个？", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(indent);
            ImGui.TextWrapped("• 苹果 iPhone / iPad / Mac 用户：首选「Bark」。App Store 免费下载后直接复制链接就行，不用注册账号，锁屏弹窗最快。");
            ImGui.TextWrapped("• 安卓手机 / 电脑双端用户：推荐「飞书」或「钉钉」。自己建一个 1 人的群并添加“自定义机器人”，完全免费且不会漏推。");
            ImGui.TextWrapped("• 有自己挂的 QQ 机器人：选择「OneBot」，可配合 NapCat、AstrBot、LLOneBot 等直接发送 QQ 私聊或群消息。");
            ImGui.Unindent(indent);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("2. 为什么我在游戏里测试没收到提醒？", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(indent);
            ImGui.TextWrapped("• 「常规设置」默认勾选了“仅当游戏窗口在后台时推送”。你在游戏窗口激活状态下看屏幕时，插件会自动保持安静不打扰。");
            ImGui.TextWrapped("• 想自己实测真实事件效果，请先把游戏切到后台（点一下桌面或浏览器），或者暂时取消勾选该项。");
            ImGui.TextWrapped("• 点“测试推送”按钮不受后台限制，随时都能直接发送。");
            ImGui.Unindent(indent);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("3. 如何配合 NapCat / AstrBot 使用 QQ 机器人？"))
        {
            ImGui.Indent(indent);
            ImGui.TextWrapped("• 莫古力传书通过标准 OneBot v11 的 HTTP 接口发送消息（/send_private_msg 与 /send_group_msg）。");
            ImGui.TextWrapped("• 在 NapCat 或对接端配置中新增一个“HTTP 服务器”网络配置（例如监听 0.0.0.0:3000，若配置了 Token 请记下来）。");
            ImGui.TextWrapped("• 在本插件的 OneBot 渠道里填入 http://127.0.0.1:3000（远程服务器填对应公网 IP:端口）、目标 QQ 号/群号以及 Token，点测试即可。");
            ImGui.Unindent(indent);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("4. 常用游戏内聊天指令"))
        {
            ImGui.Indent(indent);
            ImGui.TextWrapped("• /mooglepush 或 /mpush：打开或关闭「莫古力传书」主配置窗口。");
            ImGui.TextWrapped("• /mooglepush wizard：随时重新打开 3 步新手向导。");
            ImGui.Unindent(indent);
        }
    }
}
