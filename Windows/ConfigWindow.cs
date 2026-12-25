using System;
using System.Collections.Generic;
using System.Linq;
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
    private string ruleTestSample = string.Empty;
    private string? profileActionNotice;
    private bool profileActionSuccess;

    private readonly object channelTestLock = new();
    private readonly Dictionary<Guid, bool> testingChannels = new();
    private readonly Dictionary<Guid, PushLogEntry> channelTestResults = new();
    private bool testingAllChannels;
    private string? testAllResultText;
    private bool testAllSucceeded;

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

        this.Size = new Vector2(880, 620);
        this.SizeCondition = ImGuiCond.FirstUseEver;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(680, 480),
            MaximumSize = new Vector2(1500, 1080),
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

        if (!ImGui.BeginChild("GeneralScrollRegion", new Vector2(0, -1), false))
        {
            ImGui.EndChild();
            return;
        }

        ImGui.Spacing();
        this.DrawStatusBanner();
        ImGui.Spacing();

        var enabled = this.config.Enabled;
        if (ImGui.Checkbox("启用「莫古力传书」总开关", ref enabled))
        {
            this.config.Enabled = enabled;
            this.config.Save();
        }

        ImGui.Spacing();
        var onlyBg = this.config.OnlyWhenGameInBackground;
        if (ImGui.Checkbox("仅当游戏窗口在后台时推送（强烈推荐开启）", ref onlyBg))
        {
            this.config.OnlyWhenGameInBackground = onlyBg;
            this.config.Save();
        }
        ImGui.Indent(indent);
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "开启后，当你正在游戏里看着屏幕时不会打扰你；只有切出去看网页/看剧/挂机到后台时才会推送。");
        ImGui.Unindent(indent);

        ImGui.Spacing();
        var includeWorld = this.config.IncludeWorldInPlayerName;
        if (ImGui.Checkbox("推送消息中的角色名附带服务器（如 光之战士@拉诺西亚）", ref includeWorld))
        {
            this.config.IncludeWorldInPlayerName = includeWorld;
            this.config.Save();
        }

        var retryUrgent = this.config.RetryUrgentOnce;
        if (ImGui.Checkbox("排本弹窗 / 招募满员等紧急事件网络波动时自动重试 1 次", ref retryUrgent))
        {
            this.config.RetryUrgentOnce = retryUrgent;
            this.config.Save();
        }

        var maskSensitive = this.config.MaskSensitiveFields;
        if (ImGui.Checkbox("默认打码隐藏推送链接与密钥（直播 / 截图防泄露）", ref maskSensitive))
        {
            this.config.MaskSensitiveFields = maskSensitive;
            this.config.Save();
        }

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
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "说明：悄悄话、关键词、社交与死亡消息分别按此间隔防抖；排本弹窗仅在弹出瞬间提醒一次；雇员出货可单独启用合并推送。");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // 勿扰时段
        var quietEnabled = this.config.QuietHoursEnabled;
        if (ImGui.Checkbox("启用勿扰时段（在指定时间段内自动静音）", ref quietEnabled))
        {
            this.config.QuietHoursEnabled = quietEnabled;
            this.config.Save();
        }

        ImGui.Indent(indent);
        ImGui.BeginDisabled(!this.config.QuietHoursEnabled);

        var timeBoxWidth = 54f * scale;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("开始时间");
        ImGui.SameLine();
        var startHour = this.config.QuietStartHour;
        ImGui.SetNextItemWidth(timeBoxWidth);
        if (ImGui.DragInt("##QuietStartH", ref startHour, 0.2f, 0, 23, "%02d"))
        {
            this.config.QuietStartHour = Math.Clamp(startHour, 0, 23);
        }
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.config.Save();
        }

        ImGui.SameLine();
        ImGui.TextUnformatted(":");
        ImGui.SameLine();
        var startMin = this.config.QuietStartMinute;
        ImGui.SetNextItemWidth(timeBoxWidth);
        if (ImGui.DragInt("##QuietStartM", ref startMin, 0.5f, 0, 59, "%02d"))
        {
            this.config.QuietStartMinute = Math.Clamp(startMin, 0, 59);
        }
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.config.Save();
        }

        ImGui.SameLine();
        ImGui.TextUnformatted("  至  ");
        ImGui.SameLine();
        var endHour = this.config.QuietEndHour;
        ImGui.SetNextItemWidth(timeBoxWidth);
        if (ImGui.DragInt("##QuietEndH", ref endHour, 0.2f, 0, 23, "%02d"))
        {
            this.config.QuietEndHour = Math.Clamp(endHour, 0, 23);
        }
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.config.Save();
        }

        ImGui.SameLine();
        ImGui.TextUnformatted(":");
        ImGui.SameLine();
        var endMin = this.config.QuietEndMinute;
        ImGui.SetNextItemWidth(timeBoxWidth);
        if (ImGui.DragInt("##QuietEndM", ref endMin, 0.5f, 0, 59, "%02d"))
        {
            this.config.QuietEndMinute = Math.Clamp(endMin, 0, 59);
        }
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.config.Save();
        }

        var allowUrgent = this.config.QuietAllowUrgent;
        if (ImGui.Checkbox("勿扰期间仍然放行排本弹窗与招募满员提醒", ref allowUrgent))
        {
            this.config.QuietAllowUrgent = allowUrgent;
            this.config.Save();
        }
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "支持跨午夜时段（例如 23:00 至 08:00），拖拽数字或双击直接输入即可调整。");

        ImGui.EndDisabled();
        ImGui.Unindent(indent);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextUnformatted("快捷操作");
        if (ChannelUiHelper.ScaledButton("重新打开 3 步新手向导", 190f, 1.25f))
        {
            this.reopenWizard();
        }

        ImGui.SameLine();
        bool busyAll;
        string? allResult;
        bool allOk;
        lock (this.channelTestLock)
        {
            busyAll = this.testingAllChannels;
            allResult = this.testAllResultText;
            allOk = this.testAllSucceeded;
        }

        ImGui.BeginDisabled(busyAll || this.config.GetEnabledChannelCount() == 0);
        if (ChannelUiHelper.ScaledButton(busyAll ? "正在测试全部渠道..." : "一键测试全部已启用渠道", 190f, 1.25f))
        {
            this.TriggerTestAllEnabledChannels();
        }
        ImGui.EndDisabled();

        if (!string.IsNullOrEmpty(allResult))
        {
            ImGui.Spacing();
            ChannelUiHelper.TextWrappedColored(allOk ? ChannelUiHelper.ColorSuccess : ChannelUiHelper.ColorWarning, allResult);
        }

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("脱敏规则分享（导出/导入监听与关键词规则，不含链接与密钥）"))
        {
            ImGui.Indent(indent * 0.6f);
            ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "方便与固定队或亲友同步狩猎贝/高难事件配置。导出内容自动剔除所有推送地址、Token 与 QQ 号，可放心分享。");
            ImGui.Spacing();

            if (ChannelUiHelper.ScaledButton("复制脱敏规则到剪贴板", 180f, 1.2f))
            {
                var exported = this.config.ExportRulesJson();
                ImGui.SetClipboardText(exported);
                this.profileActionSuccess = true;
                this.profileActionNotice = "已复制脱敏规则 JSON 到剪贴板（不含任何渠道链接或密钥）。";
            }

            ImGui.SameLine();
            if (ChannelUiHelper.ScaledButton("从剪贴板导入规则", 150f, 1.2f))
            {
                var clipboard = ImGui.GetClipboardText();
                this.profileActionSuccess = this.config.TryImportRulesJson(clipboard, out var msg);
                this.profileActionNotice = msg;
            }

            if (!string.IsNullOrEmpty(this.profileActionNotice))
            {
                ImGui.Spacing();
                ChannelUiHelper.TextWrappedColored(
                    this.profileActionSuccess ? ChannelUiHelper.ColorSuccess : ChannelUiHelper.ColorError,
                    this.profileActionNotice);
            }
            ImGui.Unindent(indent * 0.6f);
        }

        ImGui.EndChild();
    }

    private void DrawStatusBanner()
    {
        var enabledChannels = this.config.GetEnabledChannelCount();
        var stats = this.dispatcher.GetStatsSnapshot();
        var inBackground = WindowFocusHelper.IsGameInBackground();
        var inQuiet = this.config.IsInQuietHours(DateTimeOffset.Now);

        if (ImGui.BeginTable("StatusBannerTable", 2, ImGuiTableFlags.BordersOuter | ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var runColor = this.config.Enabled ? ChannelUiHelper.ColorSuccess : ChannelUiHelper.ColorWarning;
            ChannelUiHelper.TextWrappedColored(runColor, this.config.Enabled ? "● 监听状态：运行中" : "● 监听状态：已暂停");

            ImGui.TableNextColumn();
            var chColor = enabledChannels > 0 ? ChannelUiHelper.ColorSuccess : ChannelUiHelper.ColorError;
            ChannelUiHelper.TextWrappedColored(
                chColor,
                enabledChannels > 0
                    ? $"● 已启用渠道：{enabledChannels} 个"
                    : "● 尚未启用任何渠道（请到「推送渠道」配置）");

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var windowDesc = !this.config.OnlyWhenGameInBackground
                ? "● 窗口模式：前后台均会推送"
                : (inBackground ? "● 窗口状态：游戏在后台（待命推送）" : "● 窗口状态：游戏在前台（当前保持静默）");
            ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorAccent, windowDesc);

            ImGui.TableNextColumn();
            var quietDesc = inQuiet
                ? $"● 勿扰状态：勿扰生效中（{(this.config.QuietAllowUrgent ? "紧急事件放行" : "全部静默")}）"
                : $"● 今日推送：成功 {stats.TodaySuccessCount} 次 / 失败 {stats.TodayFailureCount} 次";
            ChannelUiHelper.TextWrappedColored(inQuiet ? ChannelUiHelper.ColorWarning : ChannelUiHelper.ColorMuted, quietDesc);

            if (stats.LastLog != null)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ChannelUiHelper.TextWrappedColored(
                    stats.LastLog.Success ? ChannelUiHelper.ColorSuccess : ChannelUiHelper.ColorError,
                    $"● 最近推送：{stats.LastLog.Time:HH:mm:ss} [{stats.LastLog.EventName}] → {stats.LastLog.ChannelName}（{(stats.LastLog.Success ? "成功" : "失败")}）");

                ImGui.TableNextColumn();
                ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, $"● 当前角色：{this.eventMonitor.GetCurrentPlayerName()}");
            }

            ImGui.EndTable();
        }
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
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "勾选你希望推送到手机/聊天软件的游戏事件（全部仅使用卫月官方安全服务接口）：");
        ImGui.Spacing();

        // 1. 高频核心事件
        var notifyDutyPop = this.config.NotifyDutyPop;
        if (ImGui.Checkbox("排本确认弹窗提醒（Duty Pop · 紧急）", ref notifyDutyPop))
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
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "有其他玩家给你发私聊时，把发送人和内容推送给你（支持被下方全局排除词过滤广告）。");
        ImGui.Unindent(indent);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // 2. 雇员相关
        var notifyRetainer = this.config.NotifyRetainerSale;
        if (ImGui.Checkbox("雇员市场出货提醒", ref notifyRetainer))
        {
            this.config.NotifyRetainerSale = notifyRetainer;
            this.config.Save();
        }
        ImGui.Indent(indent);
        ImGui.BeginDisabled(!this.config.NotifyRetainerSale);
        var mergeSales = this.config.MergeRetainerSales;
        if (ImGui.Checkbox("短时间连续出货自动合并成一条推送（防漏单也不刷屏，推荐开启）", ref mergeSales))
        {
            this.config.MergeRetainerSales = mergeSales;
            this.config.Save();
        }

        if (this.config.MergeRetainerSales)
        {
            var mergeWindow = this.config.RetainerSaleMergeWindowSeconds;
            ImGui.SetNextItemWidth(Math.Min(260f * scale, ImGui.GetContentRegionAvail().X));
            if (ImGui.SliderInt("合并等待窗口##RetainerMergeSec", ref mergeWindow, 2, 15, "%d 秒"))
            {
                this.config.RetainerSaleMergeWindowSeconds = mergeWindow;
            }
            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                this.config.Save();
            }
        }
        ImGui.EndDisabled();
        ImGui.Unindent(indent);

        ImGui.Spacing();
        var notifyVenture = this.config.NotifyRetainerVenture;
        if (ImGui.Checkbox("雇员探险归来提醒", ref notifyVenture))
        {
            this.config.NotifyRetainerVenture = notifyVenture;
            this.config.Save();
        }
        ImGui.Indent(indent);
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "当聊天框出现雇员完成探险的系统提示时立刻通知，挂机收菜不错过。");
        ImGui.Unindent(indent);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // 3. 招募板 / 小队挂机监听
        var notifyPf = this.config.NotifyPartyFinder;
        if (ImGui.Checkbox("招募板 / 小队挂机监听（等招募满员神器）", ref notifyPf))
        {
            this.config.NotifyPartyFinder = notifyPf;
            this.config.Save();
        }

        ImGui.Indent(indent);
        ImGui.BeginDisabled(!this.config.NotifyPartyFinder);
        var pfFull = this.config.NotifyPartyFull;
        if (ImGui.Checkbox("小队达到目标人数时立即提醒（紧急）##PfFull", ref pfFull))
        {
            this.config.NotifyPartyFull = pfFull;
            this.config.Save();
        }

        if (this.config.NotifyPartyFull)
        {
            ImGui.SameLine();
            var is8 = this.config.PartyFullTargetSize != 4;
            if (ImGui.RadioButton("8 人满编##Pf8", is8))
            {
                this.config.PartyFullTargetSize = 8;
                this.config.Save();
            }
            ImGui.SameLine();
            if (ImGui.RadioButton("4 人轻锐##Pf4", !is8))
            {
                this.config.PartyFullTargetSize = 4;
                this.config.Save();
            }
        }

        var pfJoinLeave = this.config.NotifyPartyMemberJoinLeave;
        if (ImGui.Checkbox("有队员加入或离开小队时提醒##PfJoinLeave", ref pfJoinLeave))
        {
            this.config.NotifyPartyMemberJoinLeave = pfJoinLeave;
            this.config.Save();
        }

        var pfExpired = this.config.NotifyPartyFinderExpired;
        if (ImGui.Checkbox("队员招募超时取消 / 结束时提醒##PfExpired", ref pfExpired))
        {
            this.config.NotifyPartyFinderExpired = pfExpired;
            this.config.Save();
        }
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "仅在大世界/主城非副本状态下追踪人数变化，避免进本加载小队时误报。");
        ImGui.EndDisabled();
        ImGui.Unindent(indent);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // 4. 提及自己 & 社交互动
        var notifyMention = this.config.NotifyMentionSelf;
        if (ImGui.Checkbox("有人提及我的角色名 / 外号时提醒", ref notifyMention))
        {
            this.config.NotifyMentionSelf = notifyMention;
            this.config.Save();
        }

        ImGui.Indent(indent);
        ImGui.BeginDisabled(!this.config.NotifyMentionSelf);
        var selfName = this.eventMonitor.GetSelfBareName();
        ChannelUiHelper.TextWrappedColored(
            ChannelUiHelper.ColorMuted,
            string.IsNullOrEmpty(selfName)
                ? "登录角色后将自动监听当前角色名；你还可以补充亲友常用的外号/简称："
                : $"已自动包含当前角色名「{selfName}」，下方可补充亲友常用的外号/简称（逗号分隔）：");
        var aliases = this.config.SelfAliases;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##SelfAliases", ref aliases, 256))
        {
            this.config.SelfAliases = aliases;
        }
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.config.Save();
        }
        ImGui.EndDisabled();
        ImGui.Unindent(indent);

        ImGui.Spacing();
        var notifySocial = this.config.NotifySocialInteraction;
        if (ImGui.Checkbox("社交互动与防错过提醒（组队邀请 / 交易 / 邮件 / 离开）", ref notifySocial))
        {
            this.config.NotifySocialInteraction = notifySocial;
            this.config.Save();
        }

        ImGui.Indent(indent);
        ImGui.BeginDisabled(!this.config.NotifySocialInteraction);
        if (ImGui.BeginTable("SocialEventsTable", 2, ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var invite = this.config.NotifyPartyInvite;
            if (ImGui.Checkbox("收到组队邀请##SocInvite", ref invite))
            {
                this.config.NotifyPartyInvite = invite;
                this.config.Save();
            }

            ImGui.TableNextColumn();
            var trade = this.config.NotifyTradeRequest;
            if (ImGui.Checkbox("收到交易申请##SocTrade", ref trade))
            {
                this.config.NotifyTradeRequest = trade;
                this.config.Save();
            }

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var mail = this.config.NotifyMoogleMail;
            if (ImGui.Checkbox("收到新莫古力邮件##SocMail", ref mail))
            {
                this.config.NotifyMoogleMail = mail;
                this.config.Save();
            }

            ImGui.TableNextColumn();
            var afk = this.config.NotifyAfkStatus;
            if (ImGui.Checkbox("角色进入自动离开（AFK）##SocAfk", ref afk))
            {
                this.config.NotifyAfkStatus = afk;
                this.config.Save();
            }

            ImGui.EndTable();
        }
        ImGui.EndDisabled();
        ImGui.Unindent(indent);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // 5. 聊天关键词与跨服狩猎贝
        var notifyKeywords = this.config.NotifyKeywords;
        if (ImGui.Checkbox("聊天关键词提醒", ref notifyKeywords))
        {
            this.config.NotifyKeywords = notifyKeywords;
            this.config.Save();
        }

        ImGui.Indent(indent);
        ImGui.BeginDisabled(!this.config.NotifyKeywords);
        ImGui.TextWrapped("关键词列表（多个关键词请用英文或中文逗号隔开，例如：招募,极神,老板,开团,S怪）");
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
        ImGui.TextUnformatted("关键词监听基础频道：");
        if (ImGui.BeginTable("KeywordBaseChannelsTable", 3, ImGuiTableFlags.SizingStretchSame))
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

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var kwLs = this.config.KeywordChannelLinkshell;
            if (ImGui.Checkbox("本服通讯贝##KwLs", ref kwLs))
            {
                this.config.KeywordChannelLinkshell = kwLs;
                this.config.Save();
            }

            ImGui.TableNextColumn();
            var kwShout = this.config.KeywordChannelSayShoutYell;
            if (ImGui.Checkbox("说话 / 喊话 / 呼喊##KwShout", ref kwShout))
            {
                this.config.KeywordChannelSayShoutYell = kwShout;
                this.config.Save();
            }

            ImGui.TableNextColumn();
            ImGui.EndTable();
        }

        ImGui.Spacing();
        var allCrossLs = this.config.AreAllCrossLinkshellsEnabled();
        if (ImGui.Checkbox("跨服通讯贝关键词监听（全选 / 全不选）##KwCrossAll", ref allCrossLs))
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
        ImGui.TextWrapped("跨服通讯贝全量转发（狩猎贝 / 通知贝神器：无需开启关键词，勾选即直接推送该跨贝消息）");
        ImGui.Indent(indent);
        if (ImGui.BeginTable("ForwardAllCrossLsTable", 4, ImGuiTableFlags.SizingStretchSame))
        {
            for (var i = 0; i < Configuration.CrossLinkshellCount; i++)
            {
                if (i % 4 == 0)
                {
                    ImGui.TableNextRow();
                }

                ImGui.TableNextColumn();
                var forwardAll = this.config.IsCrossLinkshellForwardAll(i);
                if (ImGui.Checkbox($"全推跨贝 {i + 1}##FwdCross_{i}", ref forwardAll))
                {
                    this.config.ForwardAllCrossLinkshellSlots[i] = forwardAll;
                    this.config.Save();
                }
            }
            ImGui.EndTable();
        }
        ImGui.Unindent(indent);

        ImGui.Spacing();
        ImGui.TextWrapped("全局排除词 / 黑名单（同时作用于悄悄话、提及、关键词与跨贝转发，例如：已死,晚了,谢了,金币,代练）");
        ImGui.Indent(indent);
        var excludeList = this.config.KeywordExcludeList;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##KeywordExcludeList", ref excludeList, 512))
        {
            this.config.KeywordExcludeList = excludeList;
        }
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.config.Save();
        }

        ImGui.Spacing();
        ImGui.TextWrapped("规则实时试测框（输入一句模拟聊天内容，立即检验是否命中关键词 / 提及 / 排除词）：");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputText("##RuleTestSample", ref this.ruleTestSample, 256);
        if (!string.IsNullOrWhiteSpace(this.ruleTestSample))
        {
            var (matched, summary) = this.eventMonitor.SimulateChatRuleCheck(this.ruleTestSample);
            ChannelUiHelper.TextWrappedColored(
                matched ? ChannelUiHelper.ColorSuccess : ChannelUiHelper.ColorWarning,
                summary);
        }
        ImGui.Unindent(indent);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // 6. 副本状态变更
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

        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "每次倒计时仅推送一次，取消倒计时时自动重置冷却；准备确认发起时立即通知。");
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
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "通过官方副本数据自动识别高难任务（极神/零式/绝境战/幻巧/异闻/灭暗黑之云），优先解析官方 PlayerPayload，支持本服及跨服队友识别。");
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
            lock (this.config.SyncRoot)
            {
                this.config.Channels.Add(newChannel);
            }
            this.selectedChannelId = newChannel.Id;
            this.pendingDeleteChannelId = null;
            this.config.Save();
        }

        ImGui.SameLine();
        var maskSensitive = this.config.MaskSensitiveFields;
        if (ImGui.Checkbox("隐藏链接与密钥（防直播泄露）##ChannelsMask", ref maskSensitive))
        {
            this.config.MaskSensitiveFields = maskSensitive;
            this.config.Save();
        }

        ImGui.SameLine();
        ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, $"共 {this.config.Channels.Count} 个渠道（并发独立发送，互不阻塞）。");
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
        var leftPaneWidth = Math.Clamp(availWidth * 0.36f, 230f * scale, 360f * scale);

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
                    lock (this.config.SyncRoot)
                    {
                        ch.Enabled = enabled;
                    }
                    this.config.Save();
                }

                ImGui.SameLine();
                var rawName = string.IsNullOrWhiteSpace(ch.Name) ? "未命名渠道" : ch.Name;
                var routeTag = ch.FilterEvents ? " ·分流" : string.Empty;
                var label = $"{rawName} [{Configuration.GetChannelShortName(ch.Type)}{routeTag}]";
                var isSelected = this.selectedChannelId == ch.Id;
                var selectableWidth = Math.Max(60f * scale, ImGui.GetContentRegionAvail().X - testBtnWidth - style.ItemSpacing.X);
                if (ImGui.Selectable(label, isSelected, ImGuiSelectableFlags.None, new Vector2(selectableWidth, 0)))
                {
                    this.selectedChannelId = ch.Id;
                    this.pendingDeleteChannelId = null;
                }

                if (ImGui.IsItemHovered())
                {
                    var routeInfo = ch.FilterEvents
                        ? $"仅接收 {ch.AllowedEvents.Count} 类指定事件"
                        : "接收全部已开启事件";
                    ImGui.SetTooltip($"{rawName} ({Configuration.GetChannelShortName(ch.Type)})\n状态：{(ch.Enabled ? "已启用" : "已停用")}\n分流：{routeInfo}");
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
        var indent = 16f * scale;

        ImGui.TextUnformatted("渠道名称（方便自己区分）");
        var enableLabelWidth = ImGui.CalcTextSize("启用此渠道").X + ImGui.GetFrameHeight() + style.ItemSpacing.X * 3f + 8f * scale;
        var nameInputWidth = Math.Max(140f * scale, ImGui.GetContentRegionAvail().X - enableLabelWidth);

        var name = channel.Name;
        ImGui.SetNextItemWidth(nameInputWidth);
        if (ImGui.InputText("##ChannelName", ref name, 64))
        {
            lock (this.config.SyncRoot)
            {
                channel.Name = name;
            }
        }
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.config.Save();
        }

        ImGui.SameLine();
        var enabled = channel.Enabled;
        if (ImGui.Checkbox("启用此渠道##DetailEnabled", ref enabled))
        {
            lock (this.config.SyncRoot)
            {
                channel.Enabled = enabled;
            }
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
                    lock (this.config.SyncRoot)
                    {
                        channel.Type = typeOption;
                        if (typeOption == ChannelType.OneBot && string.IsNullOrWhiteSpace(channel.Url))
                        {
                            channel.Url = "http://127.0.0.1:3000";
                        }
                        else if (typeOption == ChannelType.Ntfy && string.IsNullOrWhiteSpace(channel.Url))
                        {
                            channel.Url = "https://ntfy.sh/";
                        }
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

        bool shouldSave;
        lock (this.config.SyncRoot)
        {
            _ = ChannelUiHelper.DrawChannelCoreFields(channel, this.config.MaskSensitiveFields, out shouldSave);
        }
        if (shouldSave)
        {
            this.config.Save();
        }

        ImGui.Spacing();
        ChannelUiHelper.DrawHowToGetCollapse(channel.Type);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // 按事件分流（事件路由）
        var filterEvents = channel.FilterEvents;
        if (ImGui.Checkbox("按事件分流：此渠道仅接收指定事件（区分个人手机与固定队/亲友群）##ChannelFilterEvents", ref filterEvents))
        {
            lock (this.config.SyncRoot)
            {
                channel.FilterEvents = filterEvents;
                channel.EnsureDefaults();
            }
            this.config.Save();
        }

        if (channel.FilterEvents)
        {
            ImGui.Indent(indent);
            ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "快捷预设：");
            ImGui.SameLine();
            if (ImGui.SmallButton("全选##RouteAll"))
            {
                lock (this.config.SyncRoot)
                {
                    channel.AllowedEvents = [.. Configuration.AllRoutableEvents];
                }
                this.config.Save();
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("仅个人提醒##RoutePersonal"))
            {
                lock (this.config.SyncRoot)
                {
                    channel.AllowedEvents =
                    [
                        PushEventKind.DutyPop,
                        PushEventKind.Whisper,
                        PushEventKind.RetainerSale,
                        PushEventKind.RetainerVenture,
                        PushEventKind.MentionSelf,
                        PushEventKind.PartyFinder,
                        PushEventKind.SocialInteraction,
                    ];
                }
                this.config.Save();
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("仅副本/招募群播报##RouteGroup"))
            {
                lock (this.config.SyncRoot)
                {
                    channel.AllowedEvents =
                    [
                        PushEventKind.PartyFinder,
                        PushEventKind.DutyState,
                        PushEventKind.Keyword,
                    ];
                }
                this.config.Save();
            }

            ImGui.Spacing();
            if (ImGui.BeginTable("ChannelEventRoutingTable", 2, ImGuiTableFlags.SizingStretchSame))
            {
                for (var i = 0; i < Configuration.AllRoutableEvents.Length; i++)
                {
                    if (i % 2 == 0)
                    {
                        ImGui.TableNextRow();
                    }

                    var kind = Configuration.AllRoutableEvents[i];
                    ImGui.TableNextColumn();
                    var allowed = channel.AllowedEvents.Contains(kind);
                    if (ImGui.Checkbox($"{Configuration.GetEventKindDisplayName(kind)}##Route_{kind}", ref allowed))
                    {
                        lock (this.config.SyncRoot)
                        {
                            if (allowed && !channel.AllowedEvents.Contains(kind))
                            {
                                channel.AllowedEvents.Add(kind);
                            }
                            else if (!allowed)
                            {
                                channel.AllowedEvents.Remove(kind);
                            }
                        }
                        this.config.Save();
                    }
                }
                ImGui.EndTable();
            }

            if (channel.AllowedEvents.Count == 0)
            {
                ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorWarning, "提示：当前未勾选任何事件，此渠道除手动测试外不会收到游戏提醒。");
            }
            ImGui.Unindent(indent);
        }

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
        if (ChannelUiHelper.ScaledButton("复制此渠道", 95f, 1.25f))
        {
            PushChannel copy;
            lock (this.config.SyncRoot)
            {
                copy = channel.Clone();
                copy.Id = Guid.NewGuid();
                copy.Name = $"{channel.Name} (副本)";
                this.config.Channels.Add(copy);
            }
            this.selectedChannelId = copy.Id;
            this.pendingDeleteChannelId = null;
            this.config.Save();
            return;
        }

        ImGui.SameLine();
        if (this.pendingDeleteChannelId == channel.Id)
        {
            if (ChannelUiHelper.ScaledButton("确认删除", 90f, 1.25f))
            {
                var removedId = channel.Id;
                lock (this.config.SyncRoot)
                {
                    this.config.Channels.Remove(channel);
                }
                this.dispatcher.RemoveChannelWorker(removedId);
                lock (this.channelTestLock)
                {
                    this.testingChannels.Remove(removedId);
                    this.channelTestResults.Remove(removedId);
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

        PushChannel snapshot;
        lock (this.config.SyncRoot)
        {
            snapshot = channel.Clone();
        }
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

    private void TriggerTestAllEnabledChannels()
    {
        lock (this.channelTestLock)
        {
            if (this.testingAllChannels)
            {
                return;
            }
            this.testingAllChannels = true;
            this.testAllResultText = null;
        }

        var playerName = this.eventMonitor.GetCurrentPlayerName();
        _ = Task.Run(async () =>
        {
            var results = await this.dispatcher.SendTestToAllEnabledAsync(playerName).ConfigureAwait(false);
            var okCount = results.Count(r => r.Success);
            var failCount = results.Count - okCount;
            lock (this.channelTestLock)
            {
                this.testingAllChannels = false;
                this.testAllSucceeded = failCount == 0 && okCount > 0;
                this.testAllResultText = results.Count == 0
                    ? "当前没有已启用的推送渠道。"
                    : (failCount == 0
                        ? $"全部 {okCount} 个已启用渠道测试成功，库啵！"
                        : $"测试完成：成功 {okCount} 个，失败 {failCount} 个，请前往「推送日志」查看详细排查建议。");
            }
        });
    }

    private void DrawLogsTab()
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.Spacing();
        var logs = this.dispatcher.GetLogsSnapshot();
        var stats = this.dispatcher.GetStatsSnapshot();

        ImGui.TextUnformatted($"最近推送记录（最多保留 30 条，当前 {logs.Count} 条 | 今日成功 {stats.TodaySuccessCount} / 失败 {stats.TodayFailureCount}）");
        ImGui.SameLine();
        if (ImGui.SmallButton("清空日志"))
        {
            this.dispatcher.ClearLogs();
            logs.Clear();
        }

        ImGui.Spacing();

        if (logs.Count == 0)
        {
            ChannelUiHelper.TextWrappedColored(ChannelUiHelper.ColorMuted, "暂无推送记录。你可以点击「推送渠道」里的“测试推送”，或在游戏里输入 /mpush test 试试看！");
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
        if (!ImGui.BeginChild("HelpScrollRegion", new Vector2(0, -1), false))
        {
            ImGui.EndChild();
            return;
        }

        ImGui.Spacing();

        if (ImGui.CollapsingHeader("1. 这么多免费渠道我该选哪一个？", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(indent);
            ImGui.TextWrapped("• 苹果 iPhone / iPad / Mac：首选「Bark」。免费无需注册，支持排本弹窗突破专注模式与 30 秒持续响铃。");
            ImGui.TextWrapped("• 安卓手机（不想建群/不想注册）：首选「ntfy」，订阅一个随机主题名即可收推送；想直接微信收消息可选「PushPlus」。");
            ImGui.TextWrapped("• 安卓 / 电脑双端通用：推荐「飞书」或「钉钉」单人群机器人（安全关键词填“莫古力”即可）。");
            ImGui.TextWrapped("• 固定队 / 狩猎群 / 语音开黑：推荐「KOOK 开黑啦」或「Discord」或「OneBot QQ 机器人」。");
            ImGui.Unindent(indent);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("2. 如何在推送到固定队群时保护我的悄悄话/雇员隐私？", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(indent);
            ImGui.TextWrapped("• 在「推送渠道」中选中你的群渠道（如固定队 KOOK / QQ 群 / 飞书群）。");
            ImGui.TextWrapped("• 勾选下方的「按事件分流：此渠道仅接收指定事件」，点击「仅副本/招募群播报」预设即可！");
            ImGui.TextWrapped("• 这样悄悄话、雇员出货等个人隐私只会推到你自己的手机渠道，绝不会发到群里。");
            ImGui.Unindent(indent);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("3. 为什么我在游戏里测试没收到提醒？"))
        {
            ImGui.Indent(indent);
            ImGui.TextWrapped("• 「常规设置」默认开启了“仅当游戏窗口在后台时推送”。你在游戏里看着屏幕时会自动保持安静；切到桌面或浏览器即可实测。");
            ImGui.TextWrapped("• 请在「常规设置」顶部状态栏确认：监听已开启、已启用至少 1 个渠道、且当前不在勿扰时段内。");
            ImGui.TextWrapped("• 手动“测试推送”和 /mpush test 不受前后台或勿扰限制，随时可用。");
            ImGui.Unindent(indent);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("4. 常用聊天指令（支持做成游戏内热键宏！）"))
        {
            ImGui.Indent(indent);
            ImGui.TextWrapped("• /mpush 或 /mooglepush：打开 / 关闭主配置窗口。");
            ImGui.TextWrapped("• /mpush on / off / toggle：开启、暂停或一键切换推送总开关（放进游戏宏，出门挂机点一下即可）。");
            ImGui.TextWrapped("• /mpush bg on / off：开启或关闭“仅后台推送”模式。");
            ImGui.TextWrapped("• /mpush status：在聊天框查看当前状态、渠道数与今日推送统计。");
            ImGui.TextWrapped("• /mpush test：一键向全部已启用渠道发送测试消息。");
            ImGui.TextWrapped("• /mpush wizard：随时重新打开 3 步新手向导。");
            ImGui.Unindent(indent);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("5. 如何配合 NapCat / AstrBot 使用 QQ 机器人？"))
        {
            ImGui.Indent(indent);
            ImGui.TextWrapped("• 莫古力传书通过标准 OneBot v11 的 HTTP 接口发送消息（/send_private_msg 与 /send_group_msg）。");
            ImGui.TextWrapped("• 在 NapCat 或对接端配置中新增一个“HTTP 服务器”网络配置（例如监听 0.0.0.0:3000，若配置了 Token 请记下来）。");
            ImGui.TextWrapped("• 在本插件的 OneBot 渠道里填入 http://127.0.0.1:3000（远程服务器填对应公网 IP:端口）、目标 QQ 号/群号以及 Token，点测试即可。");
            ImGui.Unindent(indent);
        }

        ImGui.EndChild();
    }
}
