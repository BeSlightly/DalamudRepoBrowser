using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DalamudRepoBrowser.Config;
using DalamudRepoBrowser.Services;
using DalamudRepoBrowser.UI;

namespace DalamudRepoBrowser;

/// <summary>
/// Main Dalamud plugin entry point for DalamudRepoBrowser.
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/xlrepos";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static INotificationManager NotificationManager { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;

    public Configuration Configuration { get; }

    private readonly WindowSystem windowSystem = new("DalamudRepoBrowser");
    private readonly DalamudBridge dalamudBridge;
    private readonly CatalogService catalogService;
    private readonly RepoHealthChecker healthChecker;
    private readonly PluginIconCache iconCache;
    private readonly IFontHandle headerFont;
    private readonly MainWindow mainWindow;

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Configuration.Initialize();

        dalamudBridge = new DalamudBridge(Log);
        catalogService = new CatalogService(Configuration, PluginInterface, Log);
        healthChecker = new RepoHealthChecker(Log);
        iconCache = new PluginIconCache(PluginInterface, TextureProvider, Log);
        UiWidgets.InitializeAssets(TextureProvider.GetFromManifestResource(
            typeof(Plugin).Assembly,
            "DalamudRepoBrowser.Resources.punish-logo.png"));
        headerFont = PluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(e =>
            e.OnPreBuild(tk => tk.AddDalamudDefaultFont(UiBuilder.DefaultFontSizePx * 1.32f)));
        mainWindow = new MainWindow(Configuration, catalogService, dalamudBridge, healthChecker, iconCache, headerFont);
        windowSystem.AddWindow(mainWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Opens the Aetherfeed Browser. Optional subcommands: repos, plugins, myplugins, myrepos, unused, settings.",
        });

        PluginInterface.UiBuilder.Draw += windowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi += OpenSettingsUi;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;
    }

    public void Dispose()
    {
        Configuration.Save();

        PluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenSettingsUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;

        windowSystem.RemoveAllWindows();
        mainWindow.Dispose();
        headerFont.Dispose();
        iconCache.Dispose();
        healthChecker.Dispose();
        catalogService.Dispose();

        CommandManager.RemoveHandler(CommandName);
    }

    private void OnCommand(string command, string args)
    {
        if (string.IsNullOrWhiteSpace(args))
        {
            ToggleMainUi();
            return;
        }

        mainWindow.OpenTabByName(args);
    }

    private void ToggleMainUi() => mainWindow.Toggle();

    private void OpenSettingsUi() => mainWindow.OpenSettings();
}
