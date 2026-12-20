using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Reactionary.Services;
using Reactionary.Windows;

namespace Reactionary;

public sealed class Plugin : IDalamudPlugin
{
    private const string CmdPrimary = "/reactionary";
    private const string CmdAlias = "/react";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IChatGui chatGui;
    private readonly Configuration cfg;
    private readonly ReactionEngine engine;
    private readonly ConfigWindow configWindow;
    private readonly WindowSystem windowSystem = new("Reactionary");

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IFramework framework,
        IClientState clientState,
        IDataManager dataManager,
        IUnlockState unlockState,
        IGameInteropProvider interop,
        IChatGui chatGui,
        IPluginLog log)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.chatGui = chatGui;

        cfg = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        cfg.Initialize(pluginInterface);

        var executor = new EmoteExecutor(dataManager, unlockState, log);
        engine = new ReactionEngine(cfg, executor, framework, clientState, interop, log);
        configWindow = new ConfigWindow(cfg, executor, engine);
        windowSystem.AddWindow(configWindow);

        var info = new CommandInfo(OnCommand) { HelpMessage = "Open Reactionary settings. Subcommands: on, off, toggle, reset, reply on|off|toggle." };
        commandManager.AddHandler(CmdPrimary, info);
        commandManager.AddHandler(CmdAlias, info);

        pluginInterface.UiBuilder.Draw += windowSystem.Draw;
        pluginInterface.UiBuilder.OpenConfigUi += OpenConfig;
        pluginInterface.UiBuilder.OpenMainUi += OpenConfig;
    }

    private void OpenConfig() => configWindow.IsOpen = true;

    private void OnCommand(string _, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "": configWindow.Toggle(); break;
            case "on" or "enable": SetToggle(ref cfg.Enabled, true, "Proximity auto-emote"); break;
            case "off" or "disable": SetToggle(ref cfg.Enabled, false, "Proximity auto-emote"); break;
            case "toggle": SetToggle(ref cfg.Enabled, !cfg.Enabled, "Proximity auto-emote"); break;
            case "reply on" or "reply enable": SetToggle(ref cfg.ReplyEnabled, true, "Emote reply"); break;
            case "reply off" or "reply disable": SetToggle(ref cfg.ReplyEnabled, false, "Emote reply"); break;
            case "reply toggle": SetToggle(ref cfg.ReplyEnabled, !cfg.ReplyEnabled, "Emote reply"); break;
            case "reset": engine.ResetCooldowns(); chatGui.Print("[Reactionary] All cooldowns cleared."); break;
            default: chatGui.Print($"[Reactionary] Unknown subcommand '{args.Trim()}'. Use: on, off, toggle, reset, reply on|off|toggle, or no argument to open settings."); break;
        }
    }

    private void SetToggle(ref bool flag, bool value, string label)
    {
        flag = value;
        cfg.Save();
        chatGui.Print($"[Reactionary] {label} {(value ? "enabled" : "disabled")}.");
    }

    public void Dispose()
    {
        pluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        pluginInterface.UiBuilder.OpenConfigUi -= OpenConfig;
        pluginInterface.UiBuilder.OpenMainUi -= OpenConfig;
        commandManager.RemoveHandler(CmdPrimary);
        commandManager.RemoveHandler(CmdAlias);
        windowSystem.RemoveAllWindows();
        configWindow.Dispose();
        engine.Dispose();
    }
}
