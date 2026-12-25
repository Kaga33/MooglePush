using System;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using MooglePush.Services;
using MooglePush.Windows;

namespace MooglePush;

/// <summary>
/// 莫古力传书（MooglePush）插件主入口。
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    private const string MainCommand = "/mooglepush";
    private const string AliasCommand = "/mpush";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IChatGui chatGui;
    private readonly WindowSystem windowSystem = new("MooglePush");

    private readonly Configuration configuration;
    private readonly WebhookDispatcher webhookDispatcher;
    private readonly EventMonitor eventMonitor;
    private readonly ConfigWindow configWindow;
    private readonly WizardWindow wizardWindow;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IChatGui chatGui,
        IGameGui gameGui,
        IFramework framework,
        IDutyState dutyState,
        IClientState clientState,
        IPlayerState playerState,
        IDataManager dataManager,
        IPartyList partyList,
        IPluginLog pluginLog)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.chatGui = chatGui;

        this.configuration = this.pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        this.configuration.Initialize(this.pluginInterface);

        this.webhookDispatcher = new WebhookDispatcher(this.configuration, pluginLog);
        this.eventMonitor = new EventMonitor(
            this.configuration,
            this.webhookDispatcher,
            framework,
            gameGui,
            chatGui,
            dutyState,
            clientState,
            playerState,
            dataManager,
            partyList,
            pluginLog);

        this.configWindow = new ConfigWindow(
            this.configuration,
            this.webhookDispatcher,
            this.eventMonitor,
            this.OpenWizard);

        this.wizardWindow = new WizardWindow(
            this.configuration,
            this.webhookDispatcher,
            this.eventMonitor,
            this.OpenConfig);

        this.windowSystem.AddWindow(this.configWindow);
        this.windowSystem.AddWindow(this.wizardWindow);

        var commandInfo = new CommandInfo(this.OnCommand)
        {
            HelpMessage = "打开莫古力传书设置；支持子指令：on / off / toggle / bg / status / test / wizard / help。",
        };
        this.commandManager.AddHandler(MainCommand, commandInfo);
        this.commandManager.AddHandler(AliasCommand, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "莫古力传书快捷指令（/mooglepush 简写），输入 /mpush help 查看用法。",
        });

        this.pluginInterface.UiBuilder.Draw += this.DrawUi;
        this.pluginInterface.UiBuilder.OpenConfigUi += this.OpenConfig;
        this.pluginInterface.UiBuilder.OpenMainUi += this.OpenMainUi;

        if (!this.configuration.HasCompletedWizard)
        {
            this.wizardWindow.OpenFromStart();
        }
    }

    private void OnCommand(string command, string args)
    {
        var parts = args.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            this.configWindow.IsOpen = !this.configWindow.IsOpen;
            return;
        }

        var sub = parts[0].ToLowerInvariant();
        switch (sub)
        {
            case "wizard":
                this.OpenWizard();
                return;

            case "on":
                this.configuration.Enabled = true;
                this.configuration.Save();
                this.PrintChat("已开启消息推送监听（总开关：开）。");
                return;

            case "off":
                this.configuration.Enabled = false;
                this.configuration.Save();
                this.PrintChat("已暂停消息推送监听（总开关：关）。");
                return;

            case "toggle":
                this.configuration.Enabled = !this.configuration.Enabled;
                this.configuration.Save();
                this.PrintChat(this.configuration.Enabled
                    ? "已切换为【开启】消息推送监听。"
                    : "已切换为【暂停】消息推送监听。");
                return;

            case "bg":
            {
                var mode = parts.Length > 1 ? parts[1].ToLowerInvariant() : "toggle";
                this.configuration.OnlyWhenGameInBackground = mode switch
                {
                    "on" => true,
                    "off" => false,
                    _ => !this.configuration.OnlyWhenGameInBackground,
                };
                this.configuration.Save();
                this.PrintChat(this.configuration.OnlyWhenGameInBackground
                    ? "已设为【仅游戏在后台时推送】。"
                    : "已设为【游戏前后台均推送】。");
                return;
            }

            case "status":
            {
                var enabledChannels = this.configuration.GetEnabledChannelCount();
                var stats = this.webhookDispatcher.GetStatsSnapshot();
                var bgText = this.configuration.OnlyWhenGameInBackground ? "仅后台推送" : "前后台均推送";
                var quietText = this.configuration.IsInQuietHours(DateTimeOffset.Now) ? "勿扰生效中" : "正常时段";
                this.PrintChat(
                    $"当前状态：{(this.configuration.Enabled ? "运行中" : "已暂停")} | {bgText} | {quietText} | 已启用渠道：{enabledChannels} 个 | 今日推送：成功 {stats.TodaySuccessCount} / 失败 {stats.TodayFailureCount}。");
                return;
            }

            case "test":
            {
                var enabledCount = this.configuration.GetEnabledChannelCount();
                if (enabledCount == 0)
                {
                    this.PrintChat("当前没有已启用的推送渠道，请先输入 /mpush 配置并启用至少一个渠道。");
                    return;
                }

                this.PrintChat($"正在向 {enabledCount} 个已启用渠道发送测试消息...");
                var playerName = this.eventMonitor.GetCurrentPlayerName();
                _ = Task.Run(async () =>
                {
                    var results = await this.webhookDispatcher.SendTestToAllEnabledAsync(playerName).ConfigureAwait(false);
                    var okCount = results.Count(r => r.Success);
                    var failCount = results.Count - okCount;
                    this.PrintChat(failCount == 0
                        ? $"测试完成：全部 {okCount} 个渠道推送成功，库啵！"
                        : $"测试完成：成功 {okCount} 个，失败 {failCount} 个，请打开 /mpush 查看「推送日志」排查建议。");
                });
                return;
            }

            case "help":
                this.PrintChat("常用指令：/mpush（打开设置）、/mpush on|off|toggle（开关推送）、/mpush bg [on|off]（切换仅后台模式）、/mpush status（查看状态）、/mpush test（一键测试）、/mpush wizard（新手向导）。");
                return;

            default:
                this.PrintChat($"未识别的子指令「{parts[0]}」，输入 /mpush help 可查看全部用法。");
                return;
        }
    }

    private void PrintChat(string message)
    {
        this.chatGui.Print($"[莫古力传书] {message}");
    }

    private void OpenMainUi()
    {
        if (!this.configuration.HasCompletedWizard)
        {
            this.OpenWizard();
            return;
        }

        this.OpenConfig();
    }

    private void OpenConfig()
    {
        this.configWindow.IsOpen = true;
    }

    private void OpenWizard()
    {
        this.wizardWindow.OpenFromStart();
    }

    private void DrawUi()
    {
        this.windowSystem.Draw();
    }

    public void Dispose()
    {
        this.pluginInterface.UiBuilder.Draw -= this.DrawUi;
        this.pluginInterface.UiBuilder.OpenConfigUi -= this.OpenConfig;
        this.pluginInterface.UiBuilder.OpenMainUi -= this.OpenMainUi;

        this.commandManager.RemoveHandler(MainCommand);
        this.commandManager.RemoveHandler(AliasCommand);

        this.windowSystem.RemoveAllWindows();
        this.eventMonitor.Dispose();
        this.webhookDispatcher.Dispose();
    }
}
