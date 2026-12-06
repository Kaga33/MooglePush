using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using Dalamud.Plugin;

namespace MooglePush;

public enum ChannelType
{
    Bark = 0,
    Feishu = 1,
    DingTalk = 2,
    WeCom = 3,
    OneBot = 4,
    Custom = 5,
}

public enum OneBotTargetType
{
    Private = 0,
    Group = 1,
}

[Serializable]
public class PushChannel
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "新推送渠道";
    public bool Enabled { get; set; } = true;
    public ChannelType Type { get; set; } = ChannelType.Bark;

    /// <summary>
    /// 推送地址 / Bark Key / OneBot 接口地址。
    /// </summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// 加签密钥 / Token（选填）。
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

    public const string DefaultCustomTemplate =
        "{\n  \"event\": \"{{event}}\",\n  \"title\": \"{{title}}\",\n  \"message\": \"{{message}}\",\n  \"player\": \"{{player}}\",\n  \"time\": \"{{time}}\"\n}";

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
        };
    }
}

[Serializable]
public class Configuration : IPluginConfiguration
{
    public const int CrossLinkshellCount = 8;

    public int Version { get; set; } = 1;

    // 常规设置
    public bool Enabled { get; set; } = true;
    public bool HasCompletedWizard { get; set; } = false;
    public bool OnlyWhenGameInBackground { get; set; } = true;
    public int GlobalCooldownSeconds { get; set; } = 3;

    // 事件监听配置
    public bool NotifyDutyPop { get; set; } = true;
    public bool NotifyWhisper { get; set; } = true;
    public bool NotifyKeywords { get; set; } = false;
    public string KeywordList { get; set; } = string.Empty;
    public bool KeywordChannelWhisper { get; set; } = true;
    public bool KeywordChannelFreeCompany { get; set; } = true;
    public bool KeywordChannelLinkshell { get; set; } = true;
    public bool[] KeywordCrossLinkshellSlots { get; set; } = [true, true, true, true, true, true, true, true];
    public bool KeywordChannelParty { get; set; } = true;
    public bool NotifyRetainerSale { get; set; } = true;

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
    private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pluginInterface)
    {
        this.pluginInterface = pluginInterface;
        this.GlobalCooldownSeconds = Math.Clamp(this.GlobalCooldownSeconds, 1, 60);
        this.Channels ??= [];

        if (this.KeywordCrossLinkshellSlots == null || this.KeywordCrossLinkshellSlots.Length != CrossLinkshellCount)
        {
            var migrated = new bool[CrossLinkshellCount];
            Array.Fill(migrated, this.KeywordChannelLinkshell);
            this.KeywordCrossLinkshellSlots = migrated;
        }
    }

    public bool IsCrossLinkshellEnabled(int zeroBasedIndex)
    {
        if (zeroBasedIndex < 0 || zeroBasedIndex >= this.KeywordCrossLinkshellSlots.Length)
        {
            return false;
        }

        return this.KeywordCrossLinkshellSlots[zeroBasedIndex];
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

    public void Save()
    {
        this.pluginInterface?.SavePluginConfig(this);
    }

    public static string GetChannelTypeDisplayName(ChannelType type)
    {
        return type switch
        {
            ChannelType.Bark => "Bark（苹果手机/电脑推荐）",
            ChannelType.Feishu => "飞书机器人（通用推荐）",
            ChannelType.DingTalk => "钉钉机器人（通用推荐）",
            ChannelType.WeCom => "企业微信机器人",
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
            Url = type == ChannelType.OneBot ? "http://127.0.0.1:3000" : string.Empty,
            Secret = string.Empty,
            OneBotTarget = OneBotTargetType.Private,
            OneBotTargetId = string.Empty,
            CustomHeaders = string.Empty,
            CustomBodyTemplate = PushChannel.DefaultCustomTemplate,
        };
    }
}
