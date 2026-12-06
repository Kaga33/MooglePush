using System;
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
            HelpMessage = "打开莫古力传书设置窗口；输入 /mooglepush wizard 可重新打开新手向导。",
        };
        this.commandManager.AddHandler(MainCommand, commandInfo);
        this.commandManager.AddHandler(AliasCommand, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "打开莫古力传书设置窗口（/mooglepush 简写）。",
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
        if (args.Trim().Equals("wizard", StringComparison.OrdinalIgnoreCase))
        {
            this.OpenWizard();
            return;
        }

        this.configWindow.IsOpen = !this.configWindow.IsOpen;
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
