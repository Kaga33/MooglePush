using System;
using System.Collections.Generic;
using Dalamud.Game.Chat;
using Dalamud.Game.DutyState;
using Dalamud.Game.Text;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace MooglePush.Services;

/// <summary>
/// 游戏事件监听器：仅通过 Dalamud 官方标准服务监听排本、聊天、雇员与副本状态。
/// </summary>
public sealed class EventMonitor : IDisposable
{
    private const uint ContentTypeUltimate = 28;

    private readonly Configuration config;
    private readonly WebhookDispatcher dispatcher;
    private readonly IFramework framework;
    private readonly IGameGui gameGui;
    private readonly IChatGui chatGui;
    private readonly IDutyState dutyState;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IDataManager dataManager;
    private readonly IPartyList partyList;
    private readonly IPluginLog pluginLog;

    private readonly Dictionary<string, DateTimeOffset> lastTriggeredByCategory = new();
    private readonly object cooldownLock = new();
    private bool wasDutyPopOpen;

    public EventMonitor(
        Configuration config,
        WebhookDispatcher dispatcher,
        IFramework framework,
        IGameGui gameGui,
        IChatGui chatGui,
        IDutyState dutyState,
        IClientState clientState,
        IPlayerState playerState,
        IDataManager dataManager,
        IPartyList partyList,
        IPluginLog pluginLog)
    {
        this.config = config;
        this.dispatcher = dispatcher;
        this.framework = framework;
        this.gameGui = gameGui;
        this.chatGui = chatGui;
        this.dutyState = dutyState;
        this.clientState = clientState;
        this.playerState = playerState;
        this.dataManager = dataManager;
        this.partyList = partyList;
        this.pluginLog = pluginLog;

        this.framework.Update += this.OnFrameworkUpdate;
        this.chatGui.ChatMessage += this.OnChatMessage;
        this.dutyState.DutyStarted += this.OnDutyStarted;
        this.dutyState.DutyCompleted += this.OnDutyCompleted;
        this.dutyState.DutyWiped += this.OnDutyWiped;
    }

    public string GetCurrentPlayerName()
    {
        if (this.clientState.IsLoggedIn &&
            this.playerState.IsLoaded &&
            !string.IsNullOrWhiteSpace(this.playerState.CharacterName))
        {
            return this.playerState.CharacterName;
        }

        return "光之战士";
    }

    private bool CanPushNow()
    {
        if (!this.config.Enabled)
        {
            return false;
        }

        if (!this.clientState.IsLoggedIn)
        {
            return false;
        }

        if (this.config.OnlyWhenGameInBackground && !WindowFocusHelper.IsGameInBackground())
        {
            return false;
        }

        return true;
    }

    private bool CheckAndUpdateCooldown(string categoryKey, int? overrideSeconds = null)
    {
        var cooldownSeconds = overrideSeconds ?? Math.Max(0, this.config.GlobalCooldownSeconds);
        var now = DateTimeOffset.UtcNow;

        lock (this.cooldownLock)
        {
            if (this.lastTriggeredByCategory.TryGetValue(categoryKey, out var lastTime))
            {
                if ((now - lastTime).TotalSeconds < cooldownSeconds)
                {
                    return false;
                }
            }

            this.lastTriggeredByCategory[categoryKey] = now;
            return true;
        }
    }

    private void ClearCooldown(string categoryKey)
    {
        lock (this.cooldownLock)
        {
            this.lastTriggeredByCategory.Remove(categoryKey);
        }
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        try
        {
            var addon = this.gameGui.GetAddonByName("ContentsFinderConfirm");
            var isOpen = !addon.IsNull && addon.IsReady && addon.IsVisible;

            if (isOpen && !this.wasDutyPopOpen)
            {
                this.wasDutyPopOpen = true;
                if (this.config.NotifyDutyPop && this.CanPushNow())
                {
                    this.dispatcher.Enqueue(new PushPayload(
                        EventName: "排本确认",
                        Title: "排本弹窗来了！",
                        Message: "你的任务搜索器已匹配完成，请尽快切回游戏点击“参加”！",
                        PlayerName: this.GetCurrentPlayerName(),
                        Timestamp: DateTimeOffset.Now));
                }
            }
            else if (!isOpen && this.wasDutyPopOpen)
            {
                this.wasDutyPopOpen = false;
            }
        }
        catch (Exception ex)
        {
            this.pluginLog.Warning(ex, "[MooglePush] 轮询排本弹窗状态时发生异常");
        }
    }

    private void OnChatMessage(IHandleableChatMessage chatMessage)
    {
        try
        {
            if (!this.CanPushNow())
            {
                return;
            }

            var type = chatMessage.LogKind;
            var senderName = chatMessage.Sender.TextValue?.Trim() ?? string.Empty;
            var messageText = chatMessage.Message.TextValue?.Trim() ?? string.Empty;

            if (string.IsNullOrEmpty(messageText))
            {
                return;
            }

            // 1. 雇员出货系统消息
            if (this.config.NotifyRetainerSale && IsRetainerSaleMessage(type, messageText))
            {
                if (this.CheckAndUpdateCooldown("retainer"))
                {
                    this.dispatcher.Enqueue(new PushPayload(
                        EventName: "雇员出货",
                        Title: "雇员卖出东西啦！",
                        Message: messageText,
                        PlayerName: this.GetCurrentPlayerName(),
                        Timestamp: DateTimeOffset.Now));
                }

                return;
            }

            // 2. 副本倒计时、准备确认与队员死亡（仅非玩家发言频道，避免玩家聊天误触发）
            if (this.config.NotifyDutyState && !IsPlayerChatChannel(type) && string.IsNullOrEmpty(senderName))
            {
                if (this.TryHandleDutyChatEvents(messageText))
                {
                    return;
                }
            }

            // 3. 悄悄话提醒（仅收到私聊）
            var whisperTriggered = false;
            if (this.config.NotifyWhisper && type == XivChatType.TellIncoming)
            {
                if (this.CheckAndUpdateCooldown("whisper"))
                {
                    var senderDisplay = string.IsNullOrEmpty(senderName) ? "未知玩家" : senderName;
                    this.dispatcher.Enqueue(new PushPayload(
                        EventName: "悄悄话",
                        Title: $"收到来自 {senderDisplay} 的悄悄话",
                        Message: messageText,
                        PlayerName: this.GetCurrentPlayerName(),
                        Timestamp: DateTimeOffset.Now));
                }

                whisperTriggered = true;
            }

            // 4. 聊天关键词匹配
            if (this.config.NotifyKeywords &&
                !(whisperTriggered && type == XivChatType.TellIncoming) &&
                this.IsKeywordChannelEnabled(type))
            {
                var matchedKeyword = this.FindMatchedKeyword(messageText);
                if (matchedKeyword != null && this.CheckAndUpdateCooldown("keyword"))
                {
                    var channelLabel = GetChatChannelLabel(type);
                    var content = string.IsNullOrEmpty(senderName)
                        ? $"[{channelLabel}] {messageText}"
                        : $"[{channelLabel}] {senderName}: {messageText}";

                    this.dispatcher.Enqueue(new PushPayload(
                        EventName: "关键词提醒",
                        Title: $"命中关键词「{matchedKeyword}」",
                        Message: content,
                        PlayerName: this.GetCurrentPlayerName(),
                        Timestamp: DateTimeOffset.Now));
                }
            }
        }
        catch (Exception ex)
        {
            this.pluginLog.Warning(ex, "[MooglePush] 处理聊天消息事件时发生异常");
        }
    }

    private bool TryHandleDutyChatEvents(string messageText)
    {
        // 2.1 倒计时取消时重置防抖，方便下次重新倒计时立刻提醒
        if (messageText.Contains("倒计时被取消", StringComparison.Ordinal) ||
            messageText.Contains("取消了战斗开始倒计时", StringComparison.Ordinal))
        {
            this.ClearCooldown("duty_countdown");
            return false;
        }

        // 2.2 倒计时开始（示例：距离战斗开始还有8秒！ / XX发起了战斗开始倒计时（15秒））
        if (this.config.NotifyDutyCountdown &&
            (messageText.Contains("距离战斗开始还有", StringComparison.Ordinal) ||
             messageText.Contains("发起了战斗开始倒计时", StringComparison.Ordinal)))
        {
            var countdownCooldown = Math.Max(this.config.GlobalCooldownSeconds, 12);
            if (this.CheckAndUpdateCooldown("duty_countdown", countdownCooldown))
            {
                this.dispatcher.Enqueue(new PushPayload(
                    EventName: "副本倒计时",
                    Title: "战斗倒计时开始了！",
                    Message: messageText,
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now));
            }

            return true;
        }

        // 2.3 准备确认（示例：XX发起了准备确认）
        if (this.config.NotifyDutyReadyCheck &&
            messageText.Contains("发起了准备确认", StringComparison.Ordinal))
        {
            if (this.CheckAndUpdateCooldown("duty_readycheck"))
            {
                this.dispatcher.Enqueue(new PushPayload(
                    EventName: "准备确认",
                    Title: "队伍发起了准备确认！",
                    Message: messageText,
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now));
            }

            return true;
        }

        // 2.4 队员死亡（示例：XX被XX打倒了 / XX倒下了）
        if (this.config.NotifyDutyDeath && TryExtractDefeatedVictim(messageText, out var victim))
        {
            var dutyAllowed = this.config.NotifyDutyDeathOnlyHighEnd
                ? this.IsCurrentDutyHighEnd()
                : this.IsInDuty();

            if (!dutyAllowed || !this.IsPartyMemberOrSelf(victim))
            {
                return false;
            }

            if (this.CheckAndUpdateCooldown("duty_death"))
            {
                var dutyName = this.GetCurrentDutyName();
                this.dispatcher.Enqueue(new PushPayload(
                    EventName: "队员死亡",
                    Title: $"{victim} 阵亡了！",
                    Message: $"{messageText}（{dutyName}）",
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now));
            }

            return true;
        }

        return false;
    }

    private static bool TryExtractDefeatedVictim(string messageText, out string victim)
    {
        victim = string.Empty;

        var beiIdx = messageText.IndexOf('被');
        if (beiIdx > 0 && messageText.Contains("打倒了", StringComparison.Ordinal))
        {
            victim = messageText[..beiIdx].Trim();
            return victim.Length > 0;
        }

        if (messageText.EndsWith("倒下了。", StringComparison.Ordinal) ||
            messageText.EndsWith("倒下了", StringComparison.Ordinal))
        {
            var idx = messageText.LastIndexOf("倒下了", StringComparison.Ordinal);
            if (idx > 0)
            {
                victim = messageText[..idx].Trim();
                return victim.Length > 0;
            }
        }

        return false;
    }

    private bool IsPartyMemberOrSelf(string rawVictim)
    {
        var victim = StripWorldSuffix(rawVictim);
        if (string.IsNullOrEmpty(victim))
        {
            return false;
        }

        if (victim == "你")
        {
            return true;
        }

        var selfName = this.playerState.IsLoaded ? this.playerState.CharacterName : string.Empty;
        if (!string.IsNullOrEmpty(selfName) &&
            string.Equals(victim, StripWorldSuffix(selfName), StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var member in this.partyList)
        {
            var memberName = StripWorldSuffix(member.Name.TextValue);
            if (!string.IsNullOrEmpty(memberName) &&
                string.Equals(victim, memberName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string StripWorldSuffix(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var trimmed = name.Trim();
        var atIdx = trimmed.IndexOf('@');
        return atIdx > 0 ? trimmed[..atIdx].Trim() : trimmed;
    }

    private ContentFinderCondition? GetCurrentDutyCondition()
    {
        if (this.dutyState.ContentFinderCondition.ValueNullable is { RowId: > 0 } dutyCfc)
        {
            return dutyCfc;
        }

        var territorySheet = this.dataManager.GetExcelSheet<TerritoryType>();
        var territoryRow = territorySheet?.GetRowOrDefault(this.clientState.TerritoryType);
        if (territoryRow?.ContentFinderCondition.ValueNullable is { RowId: > 0 } territoryCfc)
        {
            return territoryCfc;
        }

        return null;
    }

    private bool IsInDuty()
    {
        return this.GetCurrentDutyCondition() is { RowId: > 0 };
    }

    private bool IsCurrentDutyHighEnd()
    {
        var cfc = this.GetCurrentDutyCondition();
        if (cfc is not { RowId: > 0 } condition)
        {
            return false;
        }

        if (condition.HighEndDuty || condition.ContentType.RowId == ContentTypeUltimate)
        {
            return true;
        }

        var name = condition.Name.ExtractText();
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return name.Contains("零式", StringComparison.Ordinal) ||
               name.Contains("绝境战", StringComparison.Ordinal) ||
               name.Contains("歼殛战", StringComparison.Ordinal) ||
               name.Contains("幻巧战", StringComparison.Ordinal) ||
               name.Contains("异闻", StringComparison.Ordinal) ||
               name.Contains("灭暗黑之云", StringComparison.Ordinal);
    }

    private string GetCurrentDutyName()
    {
        var name = this.GetCurrentDutyCondition()?.Name.ExtractText();
        return string.IsNullOrWhiteSpace(name) ? $"副本区域 #{this.clientState.TerritoryType}" : name;
    }

    private static bool IsPlayerChatChannel(XivChatType type)
    {
        return type is
            XivChatType.Say or
            XivChatType.Shout or
            XivChatType.Yell or
            XivChatType.TellIncoming or
            XivChatType.TellOutgoing or
            XivChatType.Party or
            XivChatType.CrossParty or
            XivChatType.Alliance or
            XivChatType.FreeCompany or
            XivChatType.Ls1 or XivChatType.Ls2 or XivChatType.Ls3 or XivChatType.Ls4 or
            XivChatType.Ls5 or XivChatType.Ls6 or XivChatType.Ls7 or XivChatType.Ls8 or
            XivChatType.CrossLinkShell1 or XivChatType.CrossLinkShell2 or XivChatType.CrossLinkShell3 or XivChatType.CrossLinkShell4 or
            XivChatType.CrossLinkShell5 or XivChatType.CrossLinkShell6 or XivChatType.CrossLinkShell7 or XivChatType.CrossLinkShell8 or
            XivChatType.NoviceNetwork or
            XivChatType.PvPTeam or
            XivChatType.CustomEmote or
            XivChatType.StandardEmote or
            XivChatType.Echo or
            XivChatType.GmSay or XivChatType.GmShout or XivChatType.GmYell or XivChatType.GmTell or
            XivChatType.GmParty or XivChatType.GmFreeCompany or XivChatType.GmNoviceNetwork or
            XivChatType.GmLinkshell1 or XivChatType.GmLinkshell2 or XivChatType.GmLinkshell3 or XivChatType.GmLinkshell4 or
            XivChatType.GmLinkshell5 or XivChatType.GmLinkshell6 or XivChatType.GmLinkshell7 or XivChatType.GmLinkshell8;
    }

    private static bool IsRetainerSaleMessage(XivChatType type, string messageText)
    {
        if (type == XivChatType.RetainerSale)
        {
            return true;
        }

        if (type is XivChatType.SystemMessage or XivChatType.Notice)
        {
            return messageText.Contains("雇员", StringComparison.Ordinal) &&
                   (messageText.Contains("出售了", StringComparison.Ordinal) ||
                    messageText.Contains("售出", StringComparison.Ordinal));
        }

        return false;
    }

    private bool IsKeywordChannelEnabled(XivChatType type)
    {
        return type switch
        {
            XivChatType.TellIncoming => this.config.KeywordChannelWhisper,
            XivChatType.FreeCompany => this.config.KeywordChannelFreeCompany,
            XivChatType.Ls1 or XivChatType.Ls2 or XivChatType.Ls3 or XivChatType.Ls4 or
            XivChatType.Ls5 or XivChatType.Ls6 or XivChatType.Ls7 or XivChatType.Ls8
                => this.config.KeywordChannelLinkshell,
            XivChatType.CrossLinkShell1 => this.config.IsCrossLinkshellEnabled(0),
            XivChatType.CrossLinkShell2 => this.config.IsCrossLinkshellEnabled(1),
            XivChatType.CrossLinkShell3 => this.config.IsCrossLinkshellEnabled(2),
            XivChatType.CrossLinkShell4 => this.config.IsCrossLinkshellEnabled(3),
            XivChatType.CrossLinkShell5 => this.config.IsCrossLinkshellEnabled(4),
            XivChatType.CrossLinkShell6 => this.config.IsCrossLinkshellEnabled(5),
            XivChatType.CrossLinkShell7 => this.config.IsCrossLinkshellEnabled(6),
            XivChatType.CrossLinkShell8 => this.config.IsCrossLinkshellEnabled(7),
            XivChatType.Party or XivChatType.CrossParty => this.config.KeywordChannelParty,
            _ => false,
        };
    }

    private static string GetChatChannelLabel(XivChatType type)
    {
        return type switch
        {
            XivChatType.TellIncoming => "悄悄话",
            XivChatType.FreeCompany => "部队",
            XivChatType.Party or XivChatType.CrossParty => "小队",
            XivChatType.Ls1 => "本服通讯贝 1",
            XivChatType.Ls2 => "本服通讯贝 2",
            XivChatType.Ls3 => "本服通讯贝 3",
            XivChatType.Ls4 => "本服通讯贝 4",
            XivChatType.Ls5 => "本服通讯贝 5",
            XivChatType.Ls6 => "本服通讯贝 6",
            XivChatType.Ls7 => "本服通讯贝 7",
            XivChatType.Ls8 => "本服通讯贝 8",
            XivChatType.CrossLinkShell1 => "跨服通讯贝 1",
            XivChatType.CrossLinkShell2 => "跨服通讯贝 2",
            XivChatType.CrossLinkShell3 => "跨服通讯贝 3",
            XivChatType.CrossLinkShell4 => "跨服通讯贝 4",
            XivChatType.CrossLinkShell5 => "跨服通讯贝 5",
            XivChatType.CrossLinkShell6 => "跨服通讯贝 6",
            XivChatType.CrossLinkShell7 => "跨服通讯贝 7",
            XivChatType.CrossLinkShell8 => "跨服通讯贝 8",
            _ => "通讯贝",
        };
    }

    private string? FindMatchedKeyword(string messageText)
    {
        if (string.IsNullOrWhiteSpace(this.config.KeywordList))
        {
            return null;
        }

        var keywords = this.config.KeywordList.Split(
            [',', '，', ';', '；', '\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var keyword in keywords)
        {
            if (keyword.Length > 0 && messageText.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return keyword;
            }
        }

        return null;
    }

    private void OnDutyStarted(IDutyStateEventArgs args)
    {
        if (!this.config.NotifyDutyState || !this.config.NotifyDutyStarted || !this.CanPushNow())
        {
            return;
        }

        var dutyName = ResolveDutyName(args);
        this.dispatcher.Enqueue(new PushPayload(
            EventName: "副本开始",
            Title: "副本已正式开打",
            Message: $"当前副本：{dutyName}",
            PlayerName: this.GetCurrentPlayerName(),
            Timestamp: DateTimeOffset.Now));
    }

    private void OnDutyCompleted(IDutyStateEventArgs args)
    {
        if (!this.config.NotifyDutyState || !this.config.NotifyDutyCompleted || !this.CanPushNow())
        {
            return;
        }

        var dutyName = ResolveDutyName(args);
        this.dispatcher.Enqueue(new PushPayload(
            EventName: "副本通关",
            Title: "恭喜通关副本！",
            Message: $"已完成副本：{dutyName}",
            PlayerName: this.GetCurrentPlayerName(),
            Timestamp: DateTimeOffset.Now));
    }

    private void OnDutyWiped(IDutyStateEventArgs args)
    {
        if (!this.config.NotifyDutyState || !this.config.NotifyDutyWiped || !this.CanPushNow())
        {
            return;
        }

        var dutyName = ResolveDutyName(args);
        this.dispatcher.Enqueue(new PushPayload(
            EventName: "副本团灭",
            Title: "副本团灭重来",
            Message: $"当前副本全员阵亡：{dutyName}",
            PlayerName: this.GetCurrentPlayerName(),
            Timestamp: DateTimeOffset.Now));
    }

    private static string ResolveDutyName(IDutyStateEventArgs args)
    {
        var name = args.ContentFinderCondition.ValueNullable?.Name.ExtractText();
        return string.IsNullOrWhiteSpace(name) ? $"副本区域 #{args.TerritoryType}" : name;
    }

    public void Dispose()
    {
        this.framework.Update -= this.OnFrameworkUpdate;
        this.chatGui.ChatMessage -= this.OnChatMessage;
        this.dutyState.DutyStarted -= this.OnDutyStarted;
        this.dutyState.DutyCompleted -= this.OnDutyCompleted;
        this.dutyState.DutyWiped -= this.OnDutyWiped;
    }
}
