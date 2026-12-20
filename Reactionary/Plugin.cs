using Dalamud.Game.Command;
using Dalamud.Game.ClientState.Objects;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Reactionary.Services;
using Reactionary.Windows;

namespace Reactionary;

public sealed class Plugin : IDalamudPlugin
{
    private const string PrimaryCommand = "/reactionary";
    private const string AliasCommand = "/react";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IChatGui chatGui;

    private readonly Configuration configuration;
    private readonly EmoteExecutor emoteExecutor;
    private readonly EmoteListener emoteListener;
    private readonly ReactionEngine reactionEngine;
    private readonly ConfigWindow configWindow;
    private readonly WindowSystem windowSystem = new("Reactionary");

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IFramework framework,
        IObjectTable objectTable,
        ITargetManager targetManager,
        ICondition condition,
        IClientState clientState,
        IDataManager dataManager,
        IUnlockState unlockState,
        IGameInteropProvider gameInteropProvider,
        IChatGui chatGui,
        IPluginLog pluginLog)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.chatGui = chatGui;

        configuration = this.pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        configuration.Initialize(this.pluginInterface);

        emoteExecutor = new EmoteExecutor(dataManager, unlockState, pluginLog);
        emoteListener = new EmoteListener(gameInteropProvider, objectTable, pluginLog);
        reactionEngine = new ReactionEngine(
            configuration,
            emoteExecutor,
            emoteListener,
            framework,
            objectTable,
            targetManager,
            condition,
            clientState,
            pluginLog);

        configWindow = new ConfigWindow(configuration, emoteExecutor, reactionEngine);
        windowSystem.AddWindow(configWindow);

        var commandInfo = new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Reactionary settings. Subcommands: on, off, toggle, reset, reply on|off|toggle.",
        };

        this.commandManager.AddHandler(PrimaryCommand, commandInfo);
        this.commandManager.AddHandler(AliasCommand, commandInfo);

        this.pluginInterface.UiBuilder.Draw += windowSystem.Draw;
        this.pluginInterface.UiBuilder.OpenConfigUi += OpenConfig;
        this.pluginInterface.UiBuilder.OpenMainUi += OpenConfig;
    }

    private void OpenConfig()
    {
        configWindow.IsOpen = true;
    }

    private void OnCommand(string command, string args)
    {
        var arg = args.Trim().ToLowerInvariant();
        switch (arg)
        {
            case "":
                configWindow.Toggle();
                break;

            case "on":
            case "enable":
                configuration.Enabled = true;
                configuration.Save();
                chatGui.Print("[Reactionary] Proximity auto-emote enabled.");
                break;

            case "off":
            case "disable":
                configuration.Enabled = false;
                configuration.Save();
                chatGui.Print("[Reactionary] Proximity auto-emote disabled.");
                break;

            case "toggle":
                configuration.Enabled = !configuration.Enabled;
                configuration.Save();
                chatGui.Print($"[Reactionary] Proximity auto-emote {(configuration.Enabled ? "enabled" : "disabled")}.");
                break;

            case "reply on":
            case "reply enable":
                configuration.ReplyEnabled = true;
                configuration.Save();
                chatGui.Print("[Reactionary] Emote reply enabled.");
                break;

            case "reply off":
            case "reply disable":
                configuration.ReplyEnabled = false;
                configuration.Save();
                chatGui.Print("[Reactionary] Emote reply disabled.");
                break;

            case "reply toggle":
                configuration.ReplyEnabled = !configuration.ReplyEnabled;
                configuration.Save();
                chatGui.Print($"[Reactionary] Emote reply {(configuration.ReplyEnabled ? "enabled" : "disabled")}.");
                break;

            case "reset":
                reactionEngine.ResetCooldowns();
                chatGui.Print("[Reactionary] All cooldowns cleared.");
                break;

            default:
                chatGui.Print($"[Reactionary] Unknown subcommand '{args.Trim()}'. Use: on, off, toggle, reset, reply on|off|toggle, or no argument to open settings.");
                break;
        }
    }

    public void Dispose()
    {
        pluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        pluginInterface.UiBuilder.OpenConfigUi -= OpenConfig;
        pluginInterface.UiBuilder.OpenMainUi -= OpenConfig;

        commandManager.RemoveHandler(PrimaryCommand);
        commandManager.RemoveHandler(AliasCommand);

        windowSystem.RemoveAllWindows();
        configWindow.Dispose();
        reactionEngine.Dispose();
        emoteListener.Dispose();
    }
}
