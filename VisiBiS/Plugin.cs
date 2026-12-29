using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using VisiBiS.Services;
using VisiBiS.Windows;

namespace VisiBiS;

public sealed class Plugin : IDalamudPlugin
{
    public string Name => "VisiBiS";

    private const string PrimaryCommand = "/visibis";
    private const string AliasCommand = "/bis";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly WindowSystem windowSystem = new("VisiBiS");

    private readonly Configuration configuration;
    private readonly BisHttpClient httpClient;
    private readonly DiskCacheService diskCache;
    private readonly BisCatalogService catalogService;
    private readonly GameDataService gameDataService;
    private readonly AcquisitionService acquisitionService;
    private readonly NavigationService navigationService;
    private readonly InventoryTrackerService inventoryTracker;
    private readonly PluginInteropService interopService;

    private readonly MainWindow mainWindow;
    private readonly ConfigWindow configWindow;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IClientState clientState,
        IPlayerState playerState,
        IDataManager dataManager,
        IGameInventory gameInventory,
        ITextureProvider textureProvider,
        IGameGui gameGui,
        IAetheryteList aetheryteList,
        ICondition condition,
        IChatGui chatGui,
        IFramework framework,
        IPluginLog pluginLog)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;

        configuration = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        var version = typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        httpClient = new BisHttpClient(version);
        diskCache = new DiskCacheService(pluginInterface.GetPluginConfigDirectory(), pluginLog);
        diskCache.PruneStaleAsync(TimeSpan.FromDays(14));
        catalogService = new BisCatalogService(httpClient, diskCache, configuration, pluginLog);
        gameDataService = new GameDataService(dataManager, pluginLog);
        acquisitionService = new AcquisitionService(dataManager, gameDataService, pluginLog);
        navigationService = new NavigationService(pluginInterface, gameGui, aetheryteList, condition, clientState, chatGui, pluginLog);
        inventoryTracker = new InventoryTrackerService(gameInventory, clientState, framework, configuration, pluginLog);
        interopService = new PluginInteropService(pluginInterface, pluginLog);

        configWindow = new ConfigWindow(
            configuration,
            SaveConfiguration,
            catalogService,
            diskCache,
            inventoryTracker,
            () => mainWindow?.ReloadCurrentCatalog(forceRefresh: false));

        mainWindow = new MainWindow(
            configuration,
            SaveConfiguration,
            OpenConfigUi,
            catalogService,
            gameDataService,
            acquisitionService,
            navigationService,
            inventoryTracker,
            interopService,
            textureProvider,
            playerState,
            clientState,
            chatGui,
            pluginLog);

        windowSystem.AddWindow(mainWindow);
        windowSystem.AddWindow(configWindow);
        interopService.RegisterOpenMainWindowHandler(OpenMainUi);

        commandManager.AddHandler(PrimaryCommand, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open the VisiBiS Best-in-Slot gearset browser. Use '/visibis config' to open settings.",
        });

        commandManager.AddHandler(AliasCommand, new CommandInfo(OnCommand)
        {
            HelpMessage = "Alias for /visibis — open the VisiBiS Best-in-Slot browser.",
        });

        pluginInterface.UiBuilder.Draw += DrawUi;
        pluginInterface.UiBuilder.OpenMainUi += OpenMainUi;
        pluginInterface.UiBuilder.OpenConfigUi += OpenConfigUi;
    }

    private void OnCommand(string command, string args)
    {
        var trimmed = args.Trim();
        if (trimmed.Equals("config", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("settings", StringComparison.OrdinalIgnoreCase))
        {
            configWindow.Toggle();
            return;
        }

        mainWindow.Toggle();
    }

    private void DrawUi() => windowSystem.Draw();

    private void OpenMainUi() => mainWindow.IsOpen = true;

    private void OpenConfigUi() => configWindow.IsOpen = true;

    private void SaveConfiguration() => pluginInterface.SavePluginConfig(configuration);

    public void Dispose()
    {
        pluginInterface.UiBuilder.Draw -= DrawUi;
        pluginInterface.UiBuilder.OpenMainUi -= OpenMainUi;
        pluginInterface.UiBuilder.OpenConfigUi -= OpenConfigUi;

        commandManager.RemoveHandler(PrimaryCommand);
        commandManager.RemoveHandler(AliasCommand);

        windowSystem.RemoveAllWindows();
        mainWindow.Dispose();
        interopService.Dispose();
        inventoryTracker.Dispose();
        catalogService.Dispose();
        httpClient.Dispose();
    }
}
