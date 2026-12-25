using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.Chat;
using Dalamud.Game.DutyState;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace MooglePush.Services;

/// <summary>
/// 游戏事件监听器：仅通过 Dalamud 官方标准服务监听排本、招募小队、聊天、雇员、社交与副本状态。
/// </summary>
public sealed class EventMonitor : IDisposable
{
    private const uint ContentTypeUltimate = 28;
    private const long PollIntervalMs = 250;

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

    private readonly object retainerBatchLock = new();
    private readonly List<string> pendingRetainerSales = [];
    private readonly CancellationTokenSource disposeCts = new();
    private bool retainerFlushScheduled;
    private long retainerBatchGeneration;

    private long lastPollTickMs;
    private bool wasDutyPopOpen;
    private int lastPartySize = -1;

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
        this.clientState.Logout += this.OnLogout;
    }

    public string GetCurrentPlayerName()
    {
        if (this.clientState.IsLoggedIn &&
            this.playerState.IsLoaded &&
            !string.IsNullOrWhiteSpace(this.playerState.CharacterName))
        {
            var name = this.playerState.CharacterName;
            if (this.config.IncludeWorldInPlayerName)
            {
                var worldName = this.playerState.HomeWorld.ValueNullable?.Name.ToString();
                if (!string.IsNullOrWhiteSpace(worldName))
                {
                    return $"{name}@{worldName}";
                }
            }

            return name;
        }

        return "光之战士";
    }

    public string GetSelfBareName()
    {
        if (this.clientState.IsLoggedIn &&
            this.playerState.IsLoaded &&
            !string.IsNullOrWhiteSpace(this.playerState.CharacterName))
        {
            return StripWorldSuffix(this.playerState.CharacterName);
        }

        return string.Empty;
    }

    /// <summary>
    /// 供主界面“规则试测框”实时验证一段聊天文本是否会触发排除词、提及自己或关键词。
    /// </summary>
    public (bool Matched, string Summary) SimulateChatRuleCheck(string sampleText)
    {
        var trimmed = sampleText?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            return (false, "请输入一段聊天内容进行测试。");
        }

        var excluded = this.FindExcludedKeyword(trimmed);
        if (excluded != null)
        {
            return (false, $"已拦截：命中排除词「{excluded}」，该条消息不会推送。");
        }

        if (this.config.NotifyMentionSelf)
        {
            var mention = this.FindSelfMention(trimmed);
            if (mention != null)
            {
                return (true, $"会触发【提及自己】提醒（命中「{mention}」）。");
            }
        }

        if (this.config.NotifyKeywords)
        {
            var kw = this.FindMatchedKeyword(trimmed);
            if (kw != null)
            {
                return (true, $"会触发【关键词提醒】（命中关键词「{kw}」）。");
            }
        }

        if (this.config.HasAnyForwardAllCrossLinkshell())
        {
            return (false, "未命中关键词；但如果该消息来自已开启“全量转发”的跨服通讯贝，仍会被直接推送。");
        }

        return (false, "不会触发关键词或提及提醒。");
    }

    private void OnLogout(int type, int code)
    {
        this.wasDutyPopOpen = false;
        this.lastPartySize = -1;

        lock (this.cooldownLock)
        {
            this.lastTriggeredByCategory.Clear();
        }

        lock (this.retainerBatchLock)
        {
            this.pendingRetainerSales.Clear();
            this.retainerFlushScheduled = false;
            this.retainerBatchGeneration++;
        }
    }

    private bool CanPushNow(bool isUrgent = false)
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

        if (this.config.IsInQuietHours(DateTimeOffset.Now) && !(isUrgent && this.config.QuietAllowUrgent))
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
        var nowTick = Environment.TickCount64;
        if (nowTick - this.lastPollTickMs < PollIntervalMs)
        {
            return;
        }
        this.lastPollTickMs = nowTick;

        try
        {
            this.PollDutyConfirmAddon();
            this.PollPartyFinderSize();
        }
        catch (Exception ex)
        {
            this.pluginLog.Warning(ex, "[MooglePush] 轮询排本弹窗或小队状态时发生异常");
        }
    }

    private void PollDutyConfirmAddon()
    {
        var addon = this.gameGui.GetAddonByName("ContentsFinderConfirm");
        var isOpen = !addon.IsNull && addon.IsReady && addon.IsVisible;

        if (isOpen && !this.wasDutyPopOpen)
        {
            this.wasDutyPopOpen = true;
            if (this.config.NotifyDutyPop && this.CanPushNow(isUrgent: true))
            {
                this.dispatcher.Enqueue(new PushPayload(
                    Kind: PushEventKind.DutyPop,
                    EventName: "排本确认",
                    Title: "排本弹窗来了！",
                    Message: "你的任务搜索器已匹配完成，请尽快切回游戏点击“参加”！",
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now,
                    IsUrgent: true));
            }
        }
        else if (!isOpen && this.wasDutyPopOpen)
        {
            this.wasDutyPopOpen = false;
        }
    }

    private void PollPartyFinderSize()
    {
        if (!this.clientState.IsLoggedIn)
        {
            this.lastPartySize = -1;
            return;
        }

        // 在副本内跳过小队加载跳变，避免进本瞬间的 0->8 误触发“招募满员”
        if (this.IsInDuty())
        {
            this.lastPartySize = this.partyList.Length;
            return;
        }

        var currentSize = this.partyList.Length;
        if (this.lastPartySize < 0)
        {
            this.lastPartySize = currentSize;
            return;
        }

        if (currentSize == this.lastPartySize)
        {
            return;
        }

        var previousSize = this.lastPartySize;
        this.lastPartySize = currentSize;

        if (!this.config.NotifyPartyFinder)
        {
            return;
        }

        var targetSize = this.config.PartyFullTargetSize == 4 ? 4 : 8;

        // 1. 满员提醒（高优先级）：从非满员增至达到目标人数
        if (this.config.NotifyPartyFull &&
            previousSize > 0 &&
            previousSize < targetSize &&
            currentSize >= targetSize)
        {
            if (this.CanPushNow(isUrgent: true) && this.CheckAndUpdateCooldown("pf_full", 5))
            {
                this.dispatcher.Enqueue(new PushPayload(
                    Kind: PushEventKind.PartyFinder,
                    EventName: "招募满员",
                    Title: $"小队已满员（{currentSize}/{targetSize}）！",
                    Message: $"你的小队人数已从 {previousSize} 人增至 {currentSize} 人，快切回游戏准备出发吧！",
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now,
                    IsUrgent: true));
            }
            return;
        }

        // 2. 队员进出人数变化提醒
        if (this.config.NotifyPartyMemberJoinLeave && this.CanPushNow(isUrgent: false))
        {
            if (this.CheckAndUpdateCooldown("pf_member"))
            {
                string title;
                string body;
                if (currentSize == 0)
                {
                    title = "小队已解散或你已退队";
                    body = $"小队人数由 {previousSize} 人变为单人状态。";
                }
                else if (currentSize > previousSize)
                {
                    title = $"有新队员加入小队（{currentSize}/{targetSize}）";
                    body = $"当前小队人数由 {previousSize} 人增加到 {currentSize} 人。";
                }
                else
                {
                    title = $"有队员离开了小队（{currentSize}/{targetSize}）";
                    body = $"当前小队人数由 {previousSize} 人减少到 {currentSize} 人。";
                }

                this.dispatcher.Enqueue(new PushPayload(
                    Kind: PushEventKind.PartyFinder,
                    EventName: "小队变动",
                    Title: title,
                    Message: body,
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now,
                    IsUrgent: false));
            }
        }
    }

    private void OnChatMessage(IHandleableChatMessage chatMessage)
    {
        try
        {
            var type = chatMessage.LogKind;
            var senderName = chatMessage.Sender.TextValue?.Trim() ?? string.Empty;
            var messageText = chatMessage.Message.TextValue?.Trim() ?? string.Empty;

            if (string.IsNullOrEmpty(messageText))
            {
                return;
            }

            var isSystemLine = !IsPlayerChatChannel(type) && string.IsNullOrEmpty(senderName);

            // 无论前后台，收到倒计时取消提示时立刻清空倒计时冷却，避免下次重开被误吞
            if (isSystemLine &&
                (messageText.Contains("倒计时被取消", StringComparison.Ordinal) ||
                 messageText.Contains("取消了战斗开始倒计时", StringComparison.Ordinal)))
            {
                this.ClearCooldown("duty_countdown");
                return;
            }

            if (!this.CanPushNow(isUrgent: false))
            {
                return;
            }

            // 1. 雇员出货系统消息（支持短时间合并防吞）
            if (this.config.NotifyRetainerSale && IsRetainerSaleMessage(type, messageText))
            {
                this.HandleRetainerSale(messageText);
                return;
            }

            // 2. 雇员探险归来提醒
            if (isSystemLine && this.config.NotifyRetainerVenture && IsRetainerVentureMessage(messageText))
            {
                if (this.CheckAndUpdateCooldown("retainer_venture"))
                {
                    this.dispatcher.Enqueue(new PushPayload(
                        Kind: PushEventKind.RetainerVenture,
                        EventName: "雇员探险",
                        Title: "雇员探险归来啦！",
                        Message: messageText,
                        PlayerName: this.GetCurrentPlayerName(),
                        Timestamp: DateTimeOffset.Now));
                }
                return;
            }

            // 3. 招募板超时/结束系统消息
            if (isSystemLine && this.config.NotifyPartyFinder && this.config.NotifyPartyFinderExpired && IsPartyFinderEndedMessage(messageText))
            {
                if (this.CheckAndUpdateCooldown("pf_expired"))
                {
                    this.dispatcher.Enqueue(new PushPayload(
                        Kind: PushEventKind.PartyFinder,
                        EventName: "招募结束",
                        Title: "队员招募已结束或超时",
                        Message: messageText,
                        PlayerName: this.GetCurrentPlayerName(),
                        Timestamp: DateTimeOffset.Now));
                }
                return;
            }

            // 4. 社交互动与防错过系统消息（组队邀请、交易、莫古力邮件、自动离开）
            if (isSystemLine && this.config.NotifySocialInteraction)
            {
                if (this.TryHandleSocialChatEvents(messageText))
                {
                    return;
                }
            }

            // 5. 副本倒计时、准备确认与队员死亡（仅非玩家发言频道）
            if (isSystemLine && this.config.NotifyDutyState)
            {
                if (this.TryHandleDutyChatEvents(chatMessage, messageText))
                {
                    return;
                }
            }

            // 6. 悄悄话提醒（仅收到私聊）
            var whisperTriggered = false;
            if (this.config.NotifyWhisper && type == XivChatType.TellIncoming)
            {
                if (this.FindExcludedKeyword(messageText) == null && this.CheckAndUpdateCooldown("whisper"))
                {
                    var senderDisplay = string.IsNullOrEmpty(senderName) ? "未知玩家" : senderName;
                    this.dispatcher.Enqueue(new PushPayload(
                        Kind: PushEventKind.Whisper,
                        EventName: "悄悄话",
                        Title: $"收到来自 {senderDisplay} 的悄悄话",
                        Message: messageText,
                        PlayerName: this.GetCurrentPlayerName(),
                        Timestamp: DateTimeOffset.Now));
                }

                whisperTriggered = true;
            }

            // 若已在悄悄话中处理，跳过后续聊天规则，避免同一条悄悄话重复推两次
            if (whisperTriggered && type == XivChatType.TellIncoming)
            {
                return;
            }

            // 忽略玩家自己的发言，避免提及自己/关键词误触发
            if (this.IsMessageFromSelf(senderName))
            {
                return;
            }

            // 全局排除词拦截（用于过滤狩猎贝“已死/晚了”与 RMT 广告）
            if (this.FindExcludedKeyword(messageText) != null)
            {
                return;
            }

            // 7. 跨服通讯贝全量转发（狩猎贝/通知贝神器：免填关键词直接推送）
            var crossLsIndex = GetCrossLinkshellIndex(type);
            if (crossLsIndex >= 0 && this.config.IsCrossLinkshellForwardAll(crossLsIndex))
            {
                if (this.CheckAndUpdateCooldown($"crossls_all_{crossLsIndex}"))
                {
                    var channelLabel = GetChatChannelLabel(type);
                    var content = string.IsNullOrEmpty(senderName)
                        ? $"[{channelLabel}] {messageText}"
                        : $"[{channelLabel}] {senderName}: {messageText}";

                    this.dispatcher.Enqueue(new PushPayload(
                        Kind: PushEventKind.Keyword,
                        EventName: "跨贝转发",
                        Title: $"[{channelLabel}] 收到新消息",
                        Message: content,
                        PlayerName: this.GetCurrentPlayerName(),
                        Timestamp: DateTimeOffset.Now));
                }
                return;
            }

            // 8. 提及我的角色名 / 外号提醒
            if (this.config.NotifyMentionSelf && IsMentionWatchChannel(type))
            {
                var matchedTerm = this.FindSelfMention(messageText);
                if (matchedTerm != null && this.CheckAndUpdateCooldown("mention_self"))
                {
                    var channelLabel = GetChatChannelLabel(type);
                    var content = string.IsNullOrEmpty(senderName)
                        ? $"[{channelLabel}] {messageText}"
                        : $"[{channelLabel}] {senderName}: {messageText}";

                    this.dispatcher.Enqueue(new PushPayload(
                        Kind: PushEventKind.MentionSelf,
                        EventName: "提及提醒",
                        Title: $"有人在{channelLabel}提到了你（{matchedTerm}）",
                        Message: content,
                        PlayerName: this.GetCurrentPlayerName(),
                        Timestamp: DateTimeOffset.Now));
                    return;
                }
            }

            // 9. 聊天关键词匹配
            if (this.config.NotifyKeywords && this.IsKeywordChannelEnabled(type))
            {
                var matchedKeyword = this.FindMatchedKeyword(messageText);
                if (matchedKeyword != null && this.CheckAndUpdateCooldown("keyword"))
                {
                    var channelLabel = GetChatChannelLabel(type);
                    var content = string.IsNullOrEmpty(senderName)
                        ? $"[{channelLabel}] {messageText}"
                        : $"[{channelLabel}] {senderName}: {messageText}";

                    this.dispatcher.Enqueue(new PushPayload(
                        Kind: PushEventKind.Keyword,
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

    private void HandleRetainerSale(string messageText)
    {
        if (!this.config.MergeRetainerSales)
        {
            if (this.CheckAndUpdateCooldown("retainer"))
            {
                this.dispatcher.Enqueue(new PushPayload(
                    Kind: PushEventKind.RetainerSale,
                    EventName: "雇员出货",
                    Title: "雇员卖出东西啦！",
                    Message: messageText,
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now));
            }
            return;
        }

        var shouldStartTimer = false;
        long generation;
        lock (this.retainerBatchLock)
        {
            this.pendingRetainerSales.Add(messageText);
            if (!this.retainerFlushScheduled)
            {
                this.retainerFlushScheduled = true;
                shouldStartTimer = true;
            }
            generation = this.retainerBatchGeneration;
        }

        if (shouldStartTimer)
        {
            var delaySeconds = Math.Clamp(this.config.RetainerSaleMergeWindowSeconds, 2, 15);
            var playerSnapshot = this.GetCurrentPlayerName();
            _ = Task.Run(() => this.FlushRetainerSalesAfterDelayAsync(delaySeconds, playerSnapshot, generation));
        }
    }

    private async Task FlushRetainerSalesAfterDelayAsync(int delaySeconds, string playerSnapshot, long expectedGeneration)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(delaySeconds), this.disposeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        List<string> batch;
        lock (this.retainerBatchLock)
        {
            if (expectedGeneration != this.retainerBatchGeneration)
            {
                return;
            }

            this.retainerFlushScheduled = false;
            if (this.pendingRetainerSales.Count == 0)
            {
                return;
            }

            batch = [.. this.pendingRetainerSales];
            this.pendingRetainerSales.Clear();
        }

        if (batch.Count == 1)
        {
            this.dispatcher.Enqueue(new PushPayload(
                Kind: PushEventKind.RetainerSale,
                EventName: "雇员出货",
                Title: "雇员卖出东西啦！",
                Message: batch[0],
                PlayerName: playerSnapshot,
                Timestamp: DateTimeOffset.Now));
            return;
        }

        var sb = new StringBuilder();
        var displayCount = Math.Min(batch.Count, 8);
        for (var i = 0; i < displayCount; i++)
        {
            if (i > 0)
            {
                sb.Append('\n');
            }
            sb.Append("• ").Append(batch[i]);
        }

        if (batch.Count > displayCount)
        {
            sb.Append($"\n……等共 {batch.Count} 笔出货记录");
        }

        this.dispatcher.Enqueue(new PushPayload(
            Kind: PushEventKind.RetainerSale,
            EventName: "雇员出货",
            Title: $"雇员连续售出 {batch.Count} 笔物品！",
            Message: sb.ToString(),
            PlayerName: playerSnapshot,
            Timestamp: DateTimeOffset.Now));
    }

    private bool TryHandleSocialChatEvents(string messageText)
    {
        if (this.config.NotifyPartyInvite &&
            (messageText.Contains("邀请你加入小队", StringComparison.Ordinal) ||
             messageText.Contains("向你发出了加入小队的邀请", StringComparison.Ordinal)))
        {
            if (this.CheckAndUpdateCooldown("social_invite"))
            {
                this.dispatcher.Enqueue(new PushPayload(
                    Kind: PushEventKind.SocialInteraction,
                    EventName: "组队邀请",
                    Title: "收到新的组队邀请！",
                    Message: messageText,
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now));
            }
            return true;
        }

        if (this.config.NotifyTradeRequest &&
            (messageText.Contains("发起了交易", StringComparison.Ordinal) ||
             messageText.Contains("申请与你交易", StringComparison.Ordinal)))
        {
            if (this.CheckAndUpdateCooldown("social_trade"))
            {
                this.dispatcher.Enqueue(new PushPayload(
                    Kind: PushEventKind.SocialInteraction,
                    EventName: "交易申请",
                    Title: "有人向你发起交易！",
                    Message: messageText,
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now));
            }
            return true;
        }

        if (this.config.NotifyMoogleMail &&
            (messageText.Contains("莫古力邮件", StringComparison.Ordinal) &&
             (messageText.Contains("收到", StringComparison.Ordinal) ||
              messageText.Contains("新", StringComparison.Ordinal) ||
              messageText.Contains("送达", StringComparison.Ordinal))))
        {
            if (this.CheckAndUpdateCooldown("social_mail"))
            {
                this.dispatcher.Enqueue(new PushPayload(
                    Kind: PushEventKind.SocialInteraction,
                    EventName: "莫古力邮件",
                    Title: "收到新的莫古力邮件！",
                    Message: messageText,
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now));
            }
            return true;
        }

        if (this.config.NotifyAfkStatus &&
            (messageText.Contains("状态变为了离开", StringComparison.Ordinal) ||
             messageText.Contains("状态已变为离开", StringComparison.Ordinal) ||
             messageText.Contains("进入了离开状态", StringComparison.Ordinal)))
        {
            if (this.CheckAndUpdateCooldown("social_afk", 30))
            {
                this.dispatcher.Enqueue(new PushPayload(
                    Kind: PushEventKind.SocialInteraction,
                    EventName: "自动离开",
                    Title: "角色已进入自动离开（AFK）状态",
                    Message: messageText,
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now));
            }
            return true;
        }

        return false;
    }

    private bool TryHandleDutyChatEvents(IHandleableChatMessage chatMessage, string messageText)
    {
        // 倒计时开始
        if (this.config.NotifyDutyCountdown &&
            (messageText.Contains("距离战斗开始还有", StringComparison.Ordinal) ||
             messageText.Contains("发起了战斗开始倒计时", StringComparison.Ordinal)))
        {
            var countdownCooldown = Math.Max(this.config.GlobalCooldownSeconds, 12);
            if (this.CheckAndUpdateCooldown("duty_countdown", countdownCooldown))
            {
                this.dispatcher.Enqueue(new PushPayload(
                    Kind: PushEventKind.DutyState,
                    EventName: "副本倒计时",
                    Title: "战斗倒计时开始了！",
                    Message: messageText,
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now));
            }

            return true;
        }

        // 准备确认
        if (this.config.NotifyDutyReadyCheck &&
            messageText.Contains("发起了准备确认", StringComparison.Ordinal))
        {
            if (this.CheckAndUpdateCooldown("duty_readycheck"))
            {
                this.dispatcher.Enqueue(new PushPayload(
                    Kind: PushEventKind.DutyState,
                    EventName: "准备确认",
                    Title: "队伍发起了准备确认！",
                    Message: messageText,
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now));
            }

            return true;
        }

        // 队员死亡（优先读取官方 PlayerPayload 准确识别跨服队员）
        if (this.config.NotifyDutyDeath && TryExtractDefeatedVictim(chatMessage, messageText, out var victim))
        {
            var dutyAllowed = this.config.NotifyDutyDeathOnlyHighEnd
                ? this.IsCurrentDutyHighEnd()
                : this.IsInDuty();

            if (!dutyAllowed || !this.TryMatchPartyMemberOrSelf(victim, out var matchedDisplayName))
            {
                return false;
            }

            if (this.CheckAndUpdateCooldown("duty_death"))
            {
                var dutyName = this.GetCurrentDutyName();
                this.dispatcher.Enqueue(new PushPayload(
                    Kind: PushEventKind.DutyState,
                    EventName: "队员死亡",
                    Title: $"{matchedDisplayName} 阵亡了！",
                    Message: $"{messageText}（{dutyName}）",
                    PlayerName: this.GetCurrentPlayerName(),
                    Timestamp: DateTimeOffset.Now));
            }

            return true;
        }

        return false;
    }

    private static bool TryExtractDefeatedVictim(IHandleableChatMessage chatMessage, string messageText, out string victim)
    {
        victim = string.Empty;

        var isDefeatedPattern =
            (messageText.Contains("打倒了", StringComparison.Ordinal) && messageText.IndexOf('被') > 0) ||
            messageText.EndsWith("倒下了。", StringComparison.Ordinal) ||
            messageText.EndsWith("倒下了", StringComparison.Ordinal);

        if (!isDefeatedPattern)
        {
            return false;
        }

        // 优先读取官方 SeString 中的 PlayerPayload，彻底避免跨服玩家名称拼接服务器名导致匹配失败
        var firstPlayerPayload = chatMessage.Message.Payloads.OfType<PlayerPayload>().FirstOrDefault();
        if (firstPlayerPayload != null && !string.IsNullOrWhiteSpace(firstPlayerPayload.PlayerName))
        {
            victim = firstPlayerPayload.PlayerName.Trim();
            return true;
        }

        var beiIdx = messageText.LastIndexOf('被');
        if (beiIdx > 0 && messageText.Contains("打倒了", StringComparison.Ordinal))
        {
            victim = messageText[..beiIdx].Trim();
            return victim.Length > 0;
        }

        var idx = messageText.LastIndexOf("倒下了", StringComparison.Ordinal);
        if (idx > 0)
        {
            victim = messageText[..idx].Trim();
            return victim.Length > 0;
        }

        return false;
    }

    private bool TryMatchPartyMemberOrSelf(string rawVictim, out string matchedName)
    {
        matchedName = string.Empty;
        var victim = StripWorldSuffix(rawVictim);
        if (string.IsNullOrEmpty(victim))
        {
            return false;
        }

        if (victim == "你")
        {
            matchedName = "你";
            return true;
        }

        var selfName = this.GetSelfBareName();
        if (!string.IsNullOrEmpty(selfName) && IsSameOrWorldSuffixedName(victim, selfName))
        {
            matchedName = selfName;
            return true;
        }

        foreach (var member in this.partyList)
        {
            var memberName = StripWorldSuffix(member.Name.TextValue);
            if (!string.IsNullOrEmpty(memberName) && IsSameOrWorldSuffixedName(victim, memberName))
            {
                matchedName = memberName;
                return true;
            }
        }

        return false;
    }

    private static bool IsSameOrWorldSuffixedName(string candidate, string barePlayerName)
    {
        if (string.Equals(candidate, barePlayerName, StringComparison.Ordinal))
        {
            return true;
        }

        // 兼容跨服场景下没有 @ 符号但带有跨服图标字符或服务器名后缀的情况（如 "角色名\uE05D拉诺西亚"）
        if (candidate.Length > barePlayerName.Length &&
            candidate.StartsWith(barePlayerName, StringComparison.Ordinal))
        {
            var suffix = candidate[barePlayerName.Length..];
            if (suffix[0] == '\uE05D' || suffix[0] == ' ' || suffix[0] == '@')
            {
                return true;
            }
        }

        return false;
    }

    private bool IsMessageFromSelf(string senderName)
    {
        if (string.IsNullOrWhiteSpace(senderName))
        {
            return false;
        }

        var selfName = this.GetSelfBareName();
        if (string.IsNullOrEmpty(selfName))
        {
            return false;
        }

        var bareSender = StripWorldSuffix(senderName);
        return IsSameOrWorldSuffixedName(bareSender, selfName);
    }

    private static string StripWorldSuffix(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var trimmed = name.Trim();
        var atIdx = trimmed.IndexOf('@');
        if (atIdx > 0)
        {
            trimmed = trimmed[..atIdx].Trim();
        }

        var crossIconIdx = trimmed.IndexOf('\uE05D');
        if (crossIconIdx > 0)
        {
            trimmed = trimmed[..crossIconIdx].Trim();
        }

        return trimmed;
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

        var name = condition.Name.ToString();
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
        var name = this.GetCurrentDutyCondition()?.Name.ToString();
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

    private static bool IsMentionWatchChannel(XivChatType type)
    {
        return type is
            XivChatType.Say or
            XivChatType.Shout or
            XivChatType.Yell or
            XivChatType.TellIncoming or
            XivChatType.Party or
            XivChatType.CrossParty or
            XivChatType.Alliance or
            XivChatType.FreeCompany or
            XivChatType.Ls1 or XivChatType.Ls2 or XivChatType.Ls3 or XivChatType.Ls4 or
            XivChatType.Ls5 or XivChatType.Ls6 or XivChatType.Ls7 or XivChatType.Ls8 or
            XivChatType.CrossLinkShell1 or XivChatType.CrossLinkShell2 or XivChatType.CrossLinkShell3 or XivChatType.CrossLinkShell4 or
            XivChatType.CrossLinkShell5 or XivChatType.CrossLinkShell6 or XivChatType.CrossLinkShell7 or XivChatType.CrossLinkShell8;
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

    private static bool IsRetainerVentureMessage(string messageText)
    {
        return messageText.Contains("雇员", StringComparison.Ordinal) &&
               messageText.Contains("探险", StringComparison.Ordinal) &&
               (messageText.Contains("完成", StringComparison.Ordinal) ||
                messageText.Contains("结束", StringComparison.Ordinal) ||
                messageText.Contains("归来", StringComparison.Ordinal) ||
                messageText.Contains("回来了", StringComparison.Ordinal));
    }

    private static bool IsPartyFinderEndedMessage(string messageText)
    {
        return messageText.Contains("队员招募已结束", StringComparison.Ordinal) ||
               messageText.Contains("结束了队员招募", StringComparison.Ordinal) ||
               messageText.Contains("队员招募已自动取消", StringComparison.Ordinal) ||
               messageText.Contains("自动取消了队员招募", StringComparison.Ordinal) ||
               messageText.Contains("招募时间已结束", StringComparison.Ordinal);
    }

    private static int GetCrossLinkshellIndex(XivChatType type)
    {
        return type switch
        {
            XivChatType.CrossLinkShell1 => 0,
            XivChatType.CrossLinkShell2 => 1,
            XivChatType.CrossLinkShell3 => 2,
            XivChatType.CrossLinkShell4 => 3,
            XivChatType.CrossLinkShell5 => 4,
            XivChatType.CrossLinkShell6 => 5,
            XivChatType.CrossLinkShell7 => 6,
            XivChatType.CrossLinkShell8 => 7,
            _ => -1,
        };
    }

    private bool IsKeywordChannelEnabled(XivChatType type)
    {
        var crossIdx = GetCrossLinkshellIndex(type);
        if (crossIdx >= 0)
        {
            return this.config.IsCrossLinkshellEnabled(crossIdx);
        }

        return type switch
        {
            XivChatType.TellIncoming => this.config.KeywordChannelWhisper,
            XivChatType.FreeCompany => this.config.KeywordChannelFreeCompany,
            XivChatType.Ls1 or XivChatType.Ls2 or XivChatType.Ls3 or XivChatType.Ls4 or
            XivChatType.Ls5 or XivChatType.Ls6 or XivChatType.Ls7 or XivChatType.Ls8
                => this.config.KeywordChannelLinkshell,
            XivChatType.Party or XivChatType.CrossParty => this.config.KeywordChannelParty,
            XivChatType.Say or XivChatType.Shout or XivChatType.Yell => this.config.KeywordChannelSayShoutYell,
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
            XivChatType.Alliance => "团队",
            XivChatType.Say => "说话",
            XivChatType.Shout => "喊话",
            XivChatType.Yell => "呼喊",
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

    private static string[] SplitTerms(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return raw.Split(
            [',', '，', ';', '；', '\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private string? FindExcludedKeyword(string messageText)
    {
        foreach (var term in SplitTerms(this.config.KeywordExcludeList))
        {
            if (term.Length > 0 && messageText.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                return term;
            }
        }

        return null;
    }

    private string? FindSelfMention(string messageText)
    {
        var selfName = this.GetSelfBareName();
        if (!string.IsNullOrWhiteSpace(selfName) &&
            messageText.Contains(selfName, StringComparison.OrdinalIgnoreCase))
        {
            return selfName;
        }

        foreach (var alias in SplitTerms(this.config.SelfAliases))
        {
            if (alias.Length > 0 && messageText.Contains(alias, StringComparison.OrdinalIgnoreCase))
            {
                return alias;
            }
        }

        return null;
    }

    private string? FindMatchedKeyword(string messageText)
    {
        foreach (var keyword in SplitTerms(this.config.KeywordList))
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
            Kind: PushEventKind.DutyState,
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
            Kind: PushEventKind.DutyState,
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
            Kind: PushEventKind.DutyState,
            EventName: "副本团灭",
            Title: "副本团灭重来",
            Message: $"当前副本全员阵亡：{dutyName}",
            PlayerName: this.GetCurrentPlayerName(),
            Timestamp: DateTimeOffset.Now));
    }

    private static string ResolveDutyName(IDutyStateEventArgs args)
    {
        var name = args.ContentFinderCondition.ValueNullable?.Name.ToString();
        return string.IsNullOrWhiteSpace(name) ? $"副本区域 #{args.TerritoryType}" : name;
    }

    public void Dispose()
    {
        this.disposeCts.Cancel();
        this.framework.Update -= this.OnFrameworkUpdate;
        this.chatGui.ChatMessage -= this.OnChatMessage;
        this.dutyState.DutyStarted -= this.OnDutyStarted;
        this.dutyState.DutyCompleted -= this.OnDutyCompleted;
        this.dutyState.DutyWiped -= this.OnDutyWiped;
        this.clientState.Logout -= this.OnLogout;
        this.disposeCts.Dispose();
    }
}
