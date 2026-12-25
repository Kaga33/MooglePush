using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Configuration;
using Dalamud.Plugin;
using Newtonsoft.Json;

namespace MooglePush;

public enum ChannelType
{
    Bark = 0,
    Feishu = 1,
    DingTalk = 2,
    WeCom = 3,
    OneBot = 4,
    Custom = 5,
    Ntfy = 6,
    Kook = 7,
    Discord = 8,
    PushPlus = 9,
}

public enum OneBotTargetType
{
    Private = 0,
    Group = 1,
}

public enum PushEventKind
{
    Test = 0,
    DutyPop = 1,
    Whisper = 2,
    RetainerSale = 3,
    RetainerVenture = 4,
    Keyword = 5,
    MentionSelf = 6,
    PartyFinder = 7,
    SocialInteraction = 8,
    DutyState = 9,
}

[Serializable]
public class PushChannel
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "新推送渠道";
    public bool Enabled { get; set; } = true;
    public ChannelType Type { get; set; } = ChannelType.Bark;

    /// <summary>
    /// 推送地址 / Bark Key / OneBot 接口地址 / ntfy 主题 / KOOK 频道 ID / PushPlus Token。
    /// </summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// 加签密钥 / Token（选填，KOOK 必填 Bot Token）。
    /// </summary>
    public string Secret { get; set; } = string.Empty;

    /// <summary>
    /// OneBot 推送目标类型（私聊或群聊）。
    /// </summary>
    public OneBotTargetType OneBotTarget { get; set; } = OneBotTargetType.Private;

    /// <summary>
    /// OneBot 目标 QQ 号或群号。
    /// </summary>
    public string OneBotTargetId { get; set; } = string.Empty;

    /// <summary>
    /// 仅 Custom 模式使用的自定义请求头（每行一个 Key: Value）。
    /// </summary>
    public string CustomHeaders { get; set; } = string.Empty;

    /// <summary>
    /// 仅 Custom 模式使用的 JSON 请求体模板。
    /// </summary>
    public string CustomBodyTemplate { get; set; } = DefaultCustomTemplate;

    /// <summary>
    /// Bark 专属：排本弹窗/招募满员等紧急事件启用时效性通知（突破 iOS 专注模式）。
    /// </summary>
    public bool BarkTimeSensitiveForUrgent { get; set; } = true;

    /// <summary>
    /// Bark 专属：排本弹窗/招募满员等紧急事件启用持续响铃（30 秒）。
    /// </summary>
    public bool BarkCallRingForUrgent { get; set; } = false;

    /// <summary>
    /// 是否启用按事件分流（false 表示接收全部已开启的事件）。
    /// </summary>
    public bool FilterEvents { get; set; } = false;

    /// <summary>
    /// 当 FilterEvents 为 true 时，仅接收此列表中的事件类型。
    /// </summary>
    public List<PushEventKind> AllowedEvents { get; set; } = [.. Configuration.AllRoutableEvents];

    public const string DefaultCustomTemplate =
        "{\n  \"event\": \"{{event}}\",\n  \"title\": \"{{title}}\",\n  \"message\": \"{{message}}\",\n  \"player\": \"{{player}}\",\n  \"time\": \"{{time}}\"\n}";

    public bool AcceptsEvent(PushEventKind kind)
    {
        if (kind == PushEventKind.Test || !this.FilterEvents)
        {
            return true;
        }

        return this.AllowedEvents != null && this.AllowedEvents.Contains(kind);
    }

    public void EnsureDefaults()
    {
        this.Name ??= "新推送渠道";
        this.Url ??= string.Empty;
        this.Secret ??= string.Empty;
        this.OneBotTargetId ??= string.Empty;
        this.CustomHeaders ??= string.Empty;
        if (string.IsNullOrEmpty(this.CustomBodyTemplate))
        {
            this.CustomBodyTemplate = DefaultCustomTemplate;
        }

        if (this.AllowedEvents == null)
        {
            this.AllowedEvents = [.. Configuration.AllRoutableEvents];
        }
    }

    public PushChannel Clone()
    {
        return new PushChannel
        {
            Id = this.Id,
            Name = this.Name,
            Enabled = this.Enabled,
            Type = this.Type,
            Url = this.Url,
            Secret = this.Secret,
            OneBotTarget = this.OneBotTarget,
            OneBotTargetId = this.OneBotTargetId,
            CustomHeaders = this.CustomHeaders,
            CustomBodyTemplate = this.CustomBodyTemplate,
            BarkTimeSensitiveForUrgent = this.BarkTimeSensitiveForUrgent,
            BarkCallRingForUrgent = this.BarkCallRingForUrgent,
            FilterEvents = this.FilterEvents,
            AllowedEvents = this.AllowedEvents != null ? [.. this.AllowedEvents] : [.. Configuration.AllRoutableEvents],
        };
    }
}

/// <summary>
/// 脱敏规则导出包（绝不包含任何 Webhook 地址、密钥或 QQ 号）。
/// </summary>
[Serializable]
public sealed class ExportedRuleProfile
{
    public int ProfileVersion { get; set; } = 1;
    public int GlobalCooldownSeconds { get; set; } = 3;
    public bool OnlyWhenGameInBackground { get; set; } = true;
    public bool QuietHoursEnabled { get; set; }
    public int QuietStartHour { get; set; } = 1;
    public int QuietStartMinute { get; set; }
    public int QuietEndHour { get; set; } = 8;
    public int QuietEndMinute { get; set; }
    public bool QuietAllowUrgent { get; set; } = true;

    public bool NotifyDutyPop { get; set; } = true;
    public bool NotifyWhisper { get; set; } = true;
    public bool NotifyRetainerSale { get; set; } = true;
    public bool MergeRetainerSales { get; set; } = true;
    public int RetainerSaleMergeWindowSeconds { get; set; } = 4;
    public bool NotifyRetainerVenture { get; set; }

    public bool NotifyKeywords { get; set; }
    public string KeywordList { get; set; } = string.Empty;
    public string KeywordExcludeList { get; set; } = string.Empty;
    public bool KeywordChannelWhisper { get; set; } = true;
    public bool KeywordChannelFreeCompany { get; set; } = true;
    public bool KeywordChannelLinkshell { get; set; } = true;
    public bool KeywordChannelParty { get; set; } = true;
    public bool KeywordChannelSayShoutYell { get; set; }
    public bool[] KeywordCrossLinkshellSlots { get; set; } = [true, true, true, true, true, true, true, true];
    public bool[] ForwardAllCrossLinkshellSlots { get; set; } = [false, false, false, false, false, false, false, false];

    public bool NotifyMentionSelf { get; set; }
    public string SelfAliases { get; set; } = string.Empty;

    public bool NotifyPartyFinder { get; set; }
    public bool NotifyPartyMemberJoinLeave { get; set; }
    public bool NotifyPartyFull { get; set; } = true;
    public int PartyFullTargetSize { get; set; } = 8;
    public bool NotifyPartyFinderExpired { get; set; } = true;

    public bool NotifySocialInteraction { get; set; }
    public bool NotifyPartyInvite { get; set; } = true;
    public bool NotifyTradeRequest { get; set; } = true;
    public bool NotifyMoogleMail { get; set; } = true;
    public bool NotifyAfkStatus { get; set; }

    public bool NotifyDutyState { get; set; }
    public bool NotifyDutyStarted { get; set; } = true;
    public bool NotifyDutyCompleted { get; set; } = true;
    public bool NotifyDutyWiped { get; set; } = true;
    public bool NotifyDutyCountdown { get; set; } = true;
    public bool NotifyDutyReadyCheck { get; set; } = true;
    public bool NotifyDutyDeath { get; set; } = true;
    public bool NotifyDutyDeathOnlyHighEnd { get; set; } = true;
}

[Serializable]
public class Configuration : IPluginConfiguration
{
    public const int CrossLinkshellCount = 8;

    public static readonly PushEventKind[] AllRoutableEvents =
    [
        PushEventKind.DutyPop,
        PushEventKind.Whisper,
        PushEventKind.RetainerSale,
        PushEventKind.RetainerVenture,
        PushEventKind.Keyword,
        PushEventKind.MentionSelf,
        PushEventKind.PartyFinder,
        PushEventKind.SocialInteraction,
        PushEventKind.DutyState,
    ];

    public int Version { get; set; } = 2;

    // 常规设置
    public bool Enabled { get; set; } = true;
    public bool HasCompletedWizard { get; set; } = false;
    public bool OnlyWhenGameInBackground { get; set; } = true;
    public int GlobalCooldownSeconds { get; set; } = 3;
    public bool IncludeWorldInPlayerName { get; set; } = true;
    public bool RetryUrgentOnce { get; set; } = true;
    public bool MaskSensitiveFields { get; set; } = true;

    // 勿扰时段
    public bool QuietHoursEnabled { get; set; } = false;
    public int QuietStartHour { get; set; } = 1;
    public int QuietStartMinute { get; set; } = 0;
    public int QuietEndHour { get; set; } = 8;
    public int QuietEndMinute { get; set; } = 0;
    public bool QuietAllowUrgent { get; set; } = true;

    // 基础事件监听配置
    public bool NotifyDutyPop { get; set; } = true;
    public bool NotifyWhisper { get; set; } = true;
    public bool NotifyRetainerSale { get; set; } = true;
    public bool MergeRetainerSales { get; set; } = true;
    public int RetainerSaleMergeWindowSeconds { get; set; } = 4;
    public bool NotifyRetainerVenture { get; set; } = false;

    // 聊天关键词与狩猎贝配置
    public bool NotifyKeywords { get; set; } = false;
    public string KeywordList { get; set; } = string.Empty;
    public string KeywordExcludeList { get; set; } = string.Empty;
    public bool KeywordChannelWhisper { get; set; } = true;
    public bool KeywordChannelFreeCompany { get; set; } = true;
    public bool KeywordChannelLinkshell { get; set; } = true;
    public bool[] KeywordCrossLinkshellSlots { get; set; } = [true, true, true, true, true, true, true, true];
    public bool[] ForwardAllCrossLinkshellSlots { get; set; } = [false, false, false, false, false, false, false, false];
    public bool KeywordChannelParty { get; set; } = true;
    public bool KeywordChannelSayShoutYell { get; set; } = false;

    // 提及自己
    public bool NotifyMentionSelf { get; set; } = false;
    public string SelfAliases { get; set; } = string.Empty;

    // 招募板 / 小队挂机监听
    public bool NotifyPartyFinder { get; set; } = false;
    public bool NotifyPartyMemberJoinLeave { get; set; } = false;
    public bool NotifyPartyFull { get; set; } = true;
    public int PartyFullTargetSize { get; set; } = 8;
    public bool NotifyPartyFinderExpired { get; set; } = true;

    // 社交互动与防错过
    public bool NotifySocialInteraction { get; set; } = false;
    public bool NotifyPartyInvite { get; set; } = true;
    public bool NotifyTradeRequest { get; set; } = true;
    public bool NotifyMoogleMail { get; set; } = true;
    public bool NotifyAfkStatus { get; set; } = false;

    // 副本状态监听
    public bool NotifyDutyState { get; set; } = false;
    public bool NotifyDutyStarted { get; set; } = true;
    public bool NotifyDutyCompleted { get; set; } = true;
    public bool NotifyDutyWiped { get; set; } = true;
    public bool NotifyDutyCountdown { get; set; } = true;
    public bool NotifyDutyReadyCheck { get; set; } = true;
    public bool NotifyDutyDeath { get; set; } = true;
    public bool NotifyDutyDeathOnlyHighEnd { get; set; } = true;

    // 推送渠道列表
    public List<PushChannel> Channels { get; set; } = [];

    [NonSerialized]
    internal readonly object SyncRoot = new();

    [NonSerialized]
    private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pluginInterface)
    {
        this.pluginInterface = pluginInterface;
        this.GlobalCooldownSeconds = Math.Clamp(this.GlobalCooldownSeconds, 1, 60);
        this.RetainerSaleMergeWindowSeconds = Math.Clamp(this.RetainerSaleMergeWindowSeconds, 2, 15);
        this.PartyFullTargetSize = this.PartyFullTargetSize == 4 ? 4 : 8;
        this.QuietStartHour = Math.Clamp(this.QuietStartHour, 0, 23);
        this.QuietStartMinute = Math.Clamp(this.QuietStartMinute, 0, 59);
        this.QuietEndHour = Math.Clamp(this.QuietEndHour, 0, 23);
        this.QuietEndMinute = Math.Clamp(this.QuietEndMinute, 0, 59);
        this.KeywordList ??= string.Empty;
        this.KeywordExcludeList ??= string.Empty;
        this.SelfAliases ??= string.Empty;
        this.Channels ??= [];

        foreach (var channel in this.Channels)
        {
            channel.EnsureDefaults();
        }

        if (this.KeywordCrossLinkshellSlots == null || this.KeywordCrossLinkshellSlots.Length != CrossLinkshellCount)
        {
            var migrated = new bool[CrossLinkshellCount];
            Array.Fill(migrated, this.KeywordChannelLinkshell);
            this.KeywordCrossLinkshellSlots = migrated;
        }

        if (this.ForwardAllCrossLinkshellSlots == null || this.ForwardAllCrossLinkshellSlots.Length != CrossLinkshellCount)
        {
            this.ForwardAllCrossLinkshellSlots = new bool[CrossLinkshellCount];
        }

        if (this.Version < 2)
        {
            this.Version = 2;
        }
    }

    public bool IsInQuietHours(DateTimeOffset now)
    {
        if (!this.QuietHoursEnabled)
        {
            return false;
        }

        var currentMinutes = now.Hour * 60 + now.Minute;
        var startMinutes = this.QuietStartHour * 60 + this.QuietStartMinute;
        var endMinutes = this.QuietEndHour * 60 + this.QuietEndMinute;

        if (startMinutes == endMinutes)
        {
            return false;
        }

        if (startMinutes < endMinutes)
        {
            return currentMinutes >= startMinutes && currentMinutes < endMinutes;
        }

        // 跨午夜时段（如 23:00 - 08:00）
        return currentMinutes >= startMinutes || currentMinutes < endMinutes;
    }

    public bool IsCrossLinkshellEnabled(int zeroBasedIndex)
    {
        if (zeroBasedIndex < 0 || zeroBasedIndex >= this.KeywordCrossLinkshellSlots.Length)
        {
            return false;
        }

        return this.KeywordCrossLinkshellSlots[zeroBasedIndex];
    }

    public bool IsCrossLinkshellForwardAll(int zeroBasedIndex)
    {
        if (zeroBasedIndex < 0 || zeroBasedIndex >= this.ForwardAllCrossLinkshellSlots.Length)
        {
            return false;
        }

        return this.ForwardAllCrossLinkshellSlots[zeroBasedIndex];
    }

    public bool AreAllCrossLinkshellsEnabled()
    {
        foreach (var enabled in this.KeywordCrossLinkshellSlots)
        {
            if (!enabled)
            {
                return false;
            }
        }

        return this.KeywordCrossLinkshellSlots.Length == CrossLinkshellCount;
    }

    public void SetAllCrossLinkshells(bool enabled)
    {
        if (this.KeywordCrossLinkshellSlots.Length != CrossLinkshellCount)
        {
            this.KeywordCrossLinkshellSlots = new bool[CrossLinkshellCount];
        }

        Array.Fill(this.KeywordCrossLinkshellSlots, enabled);
    }

    public bool HasAnyForwardAllCrossLinkshell()
    {
        foreach (var enabled in this.ForwardAllCrossLinkshellSlots)
        {
            if (enabled)
            {
                return true;
            }
        }

        return false;
    }

    public int GetEnabledChannelCount()
    {
        lock (this.SyncRoot)
        {
            return this.Channels.Count(c => c.Enabled);
        }
    }

    public List<PushChannel> SnapshotEnabledChannels(PushEventKind kind)
    {
        lock (this.SyncRoot)
        {
            return this.Channels
                .Where(c => c.Enabled && c.AcceptsEvent(kind))
                .Select(c => c.Clone())
                .ToList();
        }
    }

    public string ExportRulesJson()
    {
        var profile = new ExportedRuleProfile
        {
            GlobalCooldownSeconds = this.GlobalCooldownSeconds,
            OnlyWhenGameInBackground = this.OnlyWhenGameInBackground,
            QuietHoursEnabled = this.QuietHoursEnabled,
            QuietStartHour = this.QuietStartHour,
            QuietStartMinute = this.QuietStartMinute,
            QuietEndHour = this.QuietEndHour,
            QuietEndMinute = this.QuietEndMinute,
            QuietAllowUrgent = this.QuietAllowUrgent,
            NotifyDutyPop = this.NotifyDutyPop,
            NotifyWhisper = this.NotifyWhisper,
            NotifyRetainerSale = this.NotifyRetainerSale,
            MergeRetainerSales = this.MergeRetainerSales,
            RetainerSaleMergeWindowSeconds = this.RetainerSaleMergeWindowSeconds,
            NotifyRetainerVenture = this.NotifyRetainerVenture,
            NotifyKeywords = this.NotifyKeywords,
            KeywordList = this.KeywordList,
            KeywordExcludeList = this.KeywordExcludeList,
            KeywordChannelWhisper = this.KeywordChannelWhisper,
            KeywordChannelFreeCompany = this.KeywordChannelFreeCompany,
            KeywordChannelLinkshell = this.KeywordChannelLinkshell,
            KeywordChannelParty = this.KeywordChannelParty,
            KeywordChannelSayShoutYell = this.KeywordChannelSayShoutYell,
            KeywordCrossLinkshellSlots = [.. this.KeywordCrossLinkshellSlots],
            ForwardAllCrossLinkshellSlots = [.. this.ForwardAllCrossLinkshellSlots],
            NotifyMentionSelf = this.NotifyMentionSelf,
            SelfAliases = this.SelfAliases,
            NotifyPartyFinder = this.NotifyPartyFinder,
            NotifyPartyMemberJoinLeave = this.NotifyPartyMemberJoinLeave,
            NotifyPartyFull = this.NotifyPartyFull,
            PartyFullTargetSize = this.PartyFullTargetSize,
            NotifyPartyFinderExpired = this.NotifyPartyFinderExpired,
            NotifySocialInteraction = this.NotifySocialInteraction,
            NotifyPartyInvite = this.NotifyPartyInvite,
            NotifyTradeRequest = this.NotifyTradeRequest,
            NotifyMoogleMail = this.NotifyMoogleMail,
            NotifyAfkStatus = this.NotifyAfkStatus,
            NotifyDutyState = this.NotifyDutyState,
            NotifyDutyStarted = this.NotifyDutyStarted,
            NotifyDutyCompleted = this.NotifyDutyCompleted,
            NotifyDutyWiped = this.NotifyDutyWiped,
            NotifyDutyCountdown = this.NotifyDutyCountdown,
            NotifyDutyReadyCheck = this.NotifyDutyReadyCheck,
            NotifyDutyDeath = this.NotifyDutyDeath,
            NotifyDutyDeathOnlyHighEnd = this.NotifyDutyDeathOnlyHighEnd,
        };

        return JsonConvert.SerializeObject(profile, Formatting.Indented);
    }

    public bool TryImportRulesJson(string json, out string message)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            message = "导入内容为空，请先复制导出的规则配置。";
            return false;
        }

        try
        {
            var profile = JsonConvert.DeserializeObject<ExportedRuleProfile>(json);
            if (profile == null)
            {
                message = "配置格式无法识别，请确认复制了完整的 JSON 文本。";
                return false;
            }

            this.GlobalCooldownSeconds = Math.Clamp(profile.GlobalCooldownSeconds, 1, 60);
            this.OnlyWhenGameInBackground = profile.OnlyWhenGameInBackground;
            this.QuietHoursEnabled = profile.QuietHoursEnabled;
            this.QuietStartHour = Math.Clamp(profile.QuietStartHour, 0, 23);
            this.QuietStartMinute = Math.Clamp(profile.QuietStartMinute, 0, 59);
            this.QuietEndHour = Math.Clamp(profile.QuietEndHour, 0, 23);
            this.QuietEndMinute = Math.Clamp(profile.QuietEndMinute, 0, 59);
            this.QuietAllowUrgent = profile.QuietAllowUrgent;

            this.NotifyDutyPop = profile.NotifyDutyPop;
            this.NotifyWhisper = profile.NotifyWhisper;
            this.NotifyRetainerSale = profile.NotifyRetainerSale;
            this.MergeRetainerSales = profile.MergeRetainerSales;
            this.RetainerSaleMergeWindowSeconds = Math.Clamp(profile.RetainerSaleMergeWindowSeconds, 2, 15);
            this.NotifyRetainerVenture = profile.NotifyRetainerVenture;

            this.NotifyKeywords = profile.NotifyKeywords;
            this.KeywordList = profile.KeywordList ?? string.Empty;
            this.KeywordExcludeList = profile.KeywordExcludeList ?? string.Empty;
            this.KeywordChannelWhisper = profile.KeywordChannelWhisper;
            this.KeywordChannelFreeCompany = profile.KeywordChannelFreeCompany;
            this.KeywordChannelLinkshell = profile.KeywordChannelLinkshell;
            this.KeywordChannelParty = profile.KeywordChannelParty;
            this.KeywordChannelSayShoutYell = profile.KeywordChannelSayShoutYell;

            if (profile.KeywordCrossLinkshellSlots is { Length: CrossLinkshellCount })
            {
                this.KeywordCrossLinkshellSlots = [.. profile.KeywordCrossLinkshellSlots];
            }

            if (profile.ForwardAllCrossLinkshellSlots is { Length: CrossLinkshellCount })
            {
                this.ForwardAllCrossLinkshellSlots = [.. profile.ForwardAllCrossLinkshellSlots];
            }

            this.NotifyMentionSelf = profile.NotifyMentionSelf;
            this.SelfAliases = profile.SelfAliases ?? string.Empty;

            this.NotifyPartyFinder = profile.NotifyPartyFinder;
            this.NotifyPartyMemberJoinLeave = profile.NotifyPartyMemberJoinLeave;
            this.NotifyPartyFull = profile.NotifyPartyFull;
            this.PartyFullTargetSize = profile.PartyFullTargetSize == 4 ? 4 : 8;
            this.NotifyPartyFinderExpired = profile.NotifyPartyFinderExpired;

            this.NotifySocialInteraction = profile.NotifySocialInteraction;
            this.NotifyPartyInvite = profile.NotifyPartyInvite;
            this.NotifyTradeRequest = profile.NotifyTradeRequest;
            this.NotifyMoogleMail = profile.NotifyMoogleMail;
            this.NotifyAfkStatus = profile.NotifyAfkStatus;

            this.NotifyDutyState = profile.NotifyDutyState;
            this.NotifyDutyStarted = profile.NotifyDutyStarted;
            this.NotifyDutyCompleted = profile.NotifyDutyCompleted;
            this.NotifyDutyWiped = profile.NotifyDutyWiped;
            this.NotifyDutyCountdown = profile.NotifyDutyCountdown;
            this.NotifyDutyReadyCheck = profile.NotifyDutyReadyCheck;
            this.NotifyDutyDeath = profile.NotifyDutyDeath;
            this.NotifyDutyDeathOnlyHighEnd = profile.NotifyDutyDeathOnlyHighEnd;

            this.Save();
            message = "规则导入成功！你的推送渠道与密钥保持不变。";
            return true;
        }
        catch
        {
            message = "JSON 解析失败，请确认粘贴的是完整的脱敏规则文本。";
            return false;
        }
    }

    public void Save()
    {
        lock (this.SyncRoot)
        {
            this.pluginInterface?.SavePluginConfig(this);
        }
    }

    public static string GetEventKindDisplayName(PushEventKind kind)
    {
        return kind switch
        {
            PushEventKind.DutyPop => "排本确认弹窗",
            PushEventKind.Whisper => "收到悄悄话",
            PushEventKind.RetainerSale => "雇员市场出货",
            PushEventKind.RetainerVenture => "雇员探险归来",
            PushEventKind.Keyword => "聊天关键词 / 狩猎贝转发",
            PushEventKind.MentionSelf => "提及我的角色名/外号",
            PushEventKind.PartyFinder => "招募板 / 小队挂机状态",
            PushEventKind.SocialInteraction => "组队邀请 / 交易 / 邮件 / 离开",
            PushEventKind.DutyState => "副本状态（开打/通关/团灭/倒计时/死亡）",
            _ => "测试消息",
        };
    }

    public static string GetChannelTypeDisplayName(ChannelType type)
    {
        return type switch
        {
            ChannelType.Bark => "Bark（苹果手机/电脑推荐）",
            ChannelType.Feishu => "飞书机器人（安卓/电脑通用推荐）",
            ChannelType.DingTalk => "钉钉机器人（安卓/通用推荐）",
            ChannelType.WeCom => "企业微信机器人",
            ChannelType.Ntfy => "ntfy（安卓开源免注册推荐）",
            ChannelType.PushPlus => "PushPlus（微信直推）",
            ChannelType.Kook => "KOOK 开黑啦机器人（固定队/狩猎推荐）",
            ChannelType.Discord => "Discord Webhook（固定队开黑推荐）",
            ChannelType.OneBot => "OneBot QQ 机器人（NapCat / AstrBot）",
            ChannelType.Custom => "Custom（高级自定义）",
            _ => "未知渠道",
        };
    }

    public static string GetChannelShortName(ChannelType type)
    {
        return type switch
        {
            ChannelType.Bark => "Bark",
            ChannelType.Feishu => "飞书",
            ChannelType.DingTalk => "钉钉",
            ChannelType.WeCom => "企业微信",
            ChannelType.Ntfy => "ntfy",
            ChannelType.PushPlus => "PushPlus",
            ChannelType.Kook => "KOOK",
            ChannelType.Discord => "Discord",
            ChannelType.OneBot => "QQ机器人",
            ChannelType.Custom => "自定义",
            _ => "未知",
        };
    }

    public static PushChannel CreateDefaultChannel(ChannelType type)
    {
        return new PushChannel
        {
            Id = Guid.NewGuid(),
            Name = $"我的{GetChannelShortName(type)}推送",
            Enabled = true,
            Type = type,
            Url = type switch
            {
                ChannelType.OneBot => "http://127.0.0.1:3000",
                ChannelType.Ntfy => "https://ntfy.sh/",
                _ => string.Empty,
            },
            Secret = string.Empty,
            OneBotTarget = OneBotTargetType.Private,
            OneBotTargetId = string.Empty,
            CustomHeaders = string.Empty,
            CustomBodyTemplate = PushChannel.DefaultCustomTemplate,
            BarkTimeSensitiveForUrgent = true,
            BarkCallRingForUrgent = false,
            FilterEvents = false,
            AllowedEvents = [.. AllRoutableEvents],
        };
    }
}
