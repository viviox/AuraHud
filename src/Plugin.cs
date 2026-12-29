using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace AuraHud;

/// <summary>
/// Composition root. Dalamud injects the [PluginService] properties before the constructor runs;
/// everything else receives its dependencies explicitly through constructors (no static service locator
/// outside this class), which keeps the engine / renderer / UI testable and decoupled.
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    [PluginService] private static IDalamudPluginInterface PluginInterface { get; set; } = null!;
    [PluginService] private static IClientState ClientState { get; set; } = null!;
    [PluginService] private static IObjectTable ObjectTable { get; set; } = null!;
    [PluginService] private static ITargetManager TargetManager { get; set; } = null!;
    [PluginService] private static IDataManager DataManager { get; set; } = null!;
#if AURAHUD_ADMIN
    [PluginService] private static ITextureReadbackProvider Readback { get; set; } = null!;
#endif
    [PluginService] private static ITextureProvider TextureProvider { get; set; } = null!;
    [PluginService] private static ICondition Condition { get; set; } = null!;
    [PluginService] private static IPartyList PartyList { get; set; } = null!;
    [PluginService] private static IDutyState DutyState { get; set; } = null!;
    [PluginService] private static IGameGui GameGui { get; set; } = null!;
    [PluginService] private static IChatGui Chat { get; set; } = null!;
    [PluginService] private static IFramework Framework { get; set; } = null!;
    [PluginService] private static IJobGauges JobGauges { get; set; } = null!;
    [PluginService] private static ICommandManager CommandManager { get; set; } = null!;
    [PluginService] private static IPluginLog Log { get; set; } = null!;

    private const string Command = "/aurahud";

    private readonly Configuration config;
    private readonly FontManager fonts;
    private readonly GameData gameData;
    private readonly SoundService sound;
    private readonly TriggerEngine engine;
    private readonly OverlayRenderer overlay;
    private readonly WindowSystem windows = new("AuraHud");
    private readonly ConfigWindow configWindow;

    public Plugin()
    {
        config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        config.Initialize(PluginInterface);
        config.Unlocked = false;
        Loc.Apply(config.Language, ClientState.ClientLanguage);

        fonts = new FontManager(PluginInterface, Log);
        foreach (var t in config.Timelines.Where(LocalAccess.Practice)) t.Enabled = false;
#if AURAHUD_ADMIN
        LocalAccess.Initialize(Path.Combine(PluginInterface.ConfigDirectory.FullName, "local-access.hash"));
        gameData = new GameData(DataManager, TextureProvider, Log) { Readback = Readback, ExportRoot = Path.Combine(PluginInterface.ConfigDirectory.FullName, "web_export") };
#else
        gameData = new GameData(DataManager, TextureProvider, Log);
#endif
        sound = new SoundService(Log);
        engine = new TriggerEngine(config, gameData, sound, Framework, ObjectTable, TargetManager, Condition, JobGauges, ClientState, Log, PartyList, DutyState, Chat);
        overlay = new OverlayRenderer(config, engine, gameData, fonts, GameGui);

        configWindow = new ConfigWindow(config, gameData, fonts, engine, sound, overlay,
            () => ClientState.ClientLanguage,
            () => ObjectTable.LocalPlayer?.ClassJob.RowId ?? 0u);
        windows.AddWindow(configWindow);
#if AURAHUD_ADMIN
        LocalAccess.OnLock = configWindow.LeaveTools;
#endif

        CommandManager.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = LocalAccess.Help,
        });

        PluginInterface.UiBuilder.Draw += Draw;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfig;
        PluginInterface.UiBuilder.OpenMainUi += ToggleConfig;
    }

    private void Draw()
    {
        // Overlay first: the edit canvas must sit *below* the config window in ImGui's z-order.
        overlay.Draw();
        windows.Draw();
    }

    private void ToggleConfig() => configWindow.Toggle();

    private void OnCommand(string command, string args)
    {
#if AURAHUD_ADMIN
        if (LocalAccess.Command(args)) return;
#endif
        switch (args.Trim().ToLowerInvariant())
        {
            case "tlreset":
                engine.ResetRaid();
                break;
            case "unlock":
                config.Unlocked = !config.Unlocked;
                break;
            case "lock":
                config.Unlocked = false;
                break;
            case "toggle":
                config.Enabled = !config.Enabled;
                config.Save();
                break;
            case "":
                ToggleConfig();
                break;
        }
    }

    public void Dispose()
    {
#if AURAHUD_ADMIN
        LocalAccess.Lock();
        LocalAccess.OnLock = null;
#endif
        PluginInterface.UiBuilder.Draw -= Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfig;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleConfig;
        CommandManager.RemoveHandler(Command);

        windows.RemoveAllWindows();
        configWindow.Dispose();
        engine.Dispose();
        fonts.Dispose();
        config.Save();
    }
}
