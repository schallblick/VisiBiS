using System.Text.Json;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using VisiBiS.Models;

namespace VisiBiS.Services;

public sealed record AllaganToolsListEntry(string Key, string Name);

/// <summary>
/// Serialized payload exposed over VisiBiS.GetUpgradeSimulationJson for companion plugins like VisiGate.
/// </summary>
public sealed record UpgradeSimulationPayload(
    string JobAbbreviation,
    string SetName,
    List<UpgradeSimulationCandidate> Upgrades);

public sealed record UpgradeSimulationCandidate(
    int Rank,
    string Slot,
    uint BisItemId,
    string BisItemName,
    uint CurrentItemLevel,
    uint BisItemLevel,
    int ItemLevelDelta,
    bool IsLongTermRelic,
    bool CanAffordNow,
    string AcquisitionSummary);

/// <summary>
/// Provides Dalamud Inter-Plugin Communication (IPC):
/// 1. Consumer integration for Allagan Tools (create or append to tracked shopping/craft lists).
/// 2. Bidirectional integration with companion plugin VisiGate (duty readiness & unlock guides).
/// 3. Public VisiBiS IPC endpoints so other shopping, wishlist, or melding plugins can read
///    the active BiS shopping list, slot-ordered meld plan, and upgrade roadmap directly.
/// </summary>
public sealed class PluginInteropService : IDisposable
{
    private const int CurrentApiVersion = 2;

    private readonly IPluginLog log;

    // Allagan Tools IPC subscribers
    private readonly ICallGateSubscriber<bool> allaganIsInitialized;
    private readonly ICallGateSubscriber<string, Dictionary<uint, uint>, string> allaganAddNewCraftList;
    private readonly ICallGateSubscriber<Dictionary<string, string>> allaganGetCraftLists;
    private readonly ICallGateSubscriber<string, uint, uint, bool> allaganAddItemToCraftList;
    private readonly ICallGateSubscriber<string, bool> allaganEnableCraftList;

    // VisiGate companion plugin IPC subscribers
    private readonly ICallGateSubscriber<int> visiGateApiVersion;
    private readonly ICallGateSubscriber<object?> visiGateOpenMainWindow;
    private readonly ICallGateSubscriber<string> visiGateReadinessHeadline;

    // VisiBiS public IPC providers
    private readonly ICallGateProvider<int> apiVersionProvider;
    private readonly ICallGateProvider<string> activeSetNameProvider;
    private readonly ICallGateProvider<string> activeJobProvider;
    private readonly ICallGateProvider<Dictionary<uint, uint>> shoppingListProvider;
    private readonly ICallGateProvider<Dictionary<uint, uint>> fullMateriaListProvider;
    private readonly ICallGateProvider<Dictionary<uint, uint[]>> activeSetMeldsProvider;
    private readonly ICallGateProvider<string> upgradeSimulationJsonProvider;
    private readonly ICallGateProvider<object?> openMainWindowProvider;
    private readonly ICallGateProvider<Dictionary<uint, uint>, object?> shoppingListChangedEvent;

    private readonly Lock stateLock = new();
    private string activeSetName = string.Empty;
    private string activeJob = string.Empty;
    private Dictionary<uint, uint> currentShoppingList = new();
    private Dictionary<uint, uint> currentFullMateriaList = new();
    private Dictionary<uint, uint[]> currentSetMelds = new();
    private string currentUpgradeSimulationJson = string.Empty;
    private Action? onOpenMainWindow;

    // Throttled IPC status caches (avoids per-frame IpcNotReadyError exception churn at 60–144 FPS)
    private static readonly TimeSpan IpcProbeInterval = TimeSpan.FromSeconds(3);
    private DateTimeOffset lastVisiGateProbeUtc = DateTimeOffset.MinValue;
    private bool cachedVisiGateAvailable;
    private string? cachedVisiGateHeadline;
    private DateTimeOffset lastAllaganProbeUtc = DateTimeOffset.MinValue;
    private bool cachedAllaganAvailable;

    public PluginInteropService(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        this.log = log;

        // Subscribe to Allagan Tools IPC channels
        allaganIsInitialized = pluginInterface.GetIpcSubscriber<bool>("AllaganTools.IsInitialized");
        allaganAddNewCraftList = pluginInterface.GetIpcSubscriber<string, Dictionary<uint, uint>, string>("AllaganTools.AddNewCraftList");
        allaganGetCraftLists = pluginInterface.GetIpcSubscriber<Dictionary<string, string>>("AllaganTools.GetCraftLists");
        allaganAddItemToCraftList = pluginInterface.GetIpcSubscriber<string, uint, uint, bool>("AllaganTools.AddItemToCraftList");
        allaganEnableCraftList = pluginInterface.GetIpcSubscriber<string, bool>("AllaganTools.EnableCraftList");

        // Subscribe to VisiGate companion plugin IPC channels
        visiGateApiVersion = pluginInterface.GetIpcSubscriber<int>("VisiGate.ApiVersion");
        visiGateOpenMainWindow = pluginInterface.GetIpcSubscriber<object?>("VisiGate.OpenMainWindow");
        visiGateReadinessHeadline = pluginInterface.GetIpcSubscriber<string>("VisiGate.GetReadinessHeadline");

        // Register VisiBiS public IPC channels for external plugins
        apiVersionProvider = pluginInterface.GetIpcProvider<int>("VisiBiS.ApiVersion");
        activeSetNameProvider = pluginInterface.GetIpcProvider<string>("VisiBiS.GetActiveSetName");
        activeJobProvider = pluginInterface.GetIpcProvider<string>("VisiBiS.GetActiveJob");
        shoppingListProvider = pluginInterface.GetIpcProvider<Dictionary<uint, uint>>("VisiBiS.GetShoppingList");
        fullMateriaListProvider = pluginInterface.GetIpcProvider<Dictionary<uint, uint>>("VisiBiS.GetFullMateriaList");
        activeSetMeldsProvider = pluginInterface.GetIpcProvider<Dictionary<uint, uint[]>>("VisiBiS.GetActiveSetMelds");
        upgradeSimulationJsonProvider = pluginInterface.GetIpcProvider<string>("VisiBiS.GetUpgradeSimulationJson");
        openMainWindowProvider = pluginInterface.GetIpcProvider<object?>("VisiBiS.OpenMainWindow");
        shoppingListChangedEvent = pluginInterface.GetIpcProvider<Dictionary<uint, uint>, object?>("VisiBiS.ShoppingListChanged");

        apiVersionProvider.RegisterFunc(() => CurrentApiVersion);
        activeSetNameProvider.RegisterFunc(() =>
        {
            lock (stateLock)
                return activeSetName;
        });
        activeJobProvider.RegisterFunc(() =>
        {
            lock (stateLock)
                return activeJob;
        });
        shoppingListProvider.RegisterFunc(() =>
        {
            lock (stateLock)
                return new Dictionary<uint, uint>(currentShoppingList);
        });
        fullMateriaListProvider.RegisterFunc(() =>
        {
            lock (stateLock)
                return new Dictionary<uint, uint>(currentFullMateriaList);
        });
        activeSetMeldsProvider.RegisterFunc(() =>
        {
            lock (stateLock)
                return currentSetMelds.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
        });
        upgradeSimulationJsonProvider.RegisterFunc(() =>
        {
            lock (stateLock)
                return currentUpgradeSimulationJson;
        });
        openMainWindowProvider.RegisterAction(() => onOpenMainWindow?.Invoke());
    }

    public void RegisterOpenMainWindowHandler(Action handler) => onOpenMainWindow = handler;

    public void UpdateActiveSetState(
        string jobAbbreviation,
        string setName,
        Dictionary<uint, uint> shoppingList,
        Dictionary<uint, uint> fullMateriaList,
        Dictionary<uint, uint[]> orderedMeldsByGearItemId,
        IReadOnlyList<UpgradeRecommendation>? upgrades = null)
    {
        var changed = false;
        Dictionary<uint, uint> broadcastCopy;

        var simPayload = new UpgradeSimulationPayload(
            JobAbbreviation: jobAbbreviation,
            SetName: setName,
            Upgrades: (upgrades ?? [])
                .Select(u => new UpgradeSimulationCandidate(
                    Rank: u.Rank,
                    Slot: u.Slot.ToString(),
                    BisItemId: u.BisSlot.ItemId,
                    BisItemName: u.BisItemName,
                    CurrentItemLevel: u.CurrentGear?.ItemLevel ?? 0,
                    BisItemLevel: u.BisItemLevel,
                    ItemLevelDelta: u.ItemLevelDelta,
                    IsLongTermRelic: u.IsLongTermRelic,
                    CanAffordNow: u.Acquisition.CanAffordPrimary,
                    AcquisitionSummary: u.Acquisition.PrimarySummary))
                .ToList());
        var simJson = JsonSerializer.Serialize(simPayload);

        lock (stateLock)
        {
            if (activeJob != jobAbbreviation ||
                activeSetName != setName ||
                !DictionariesEqual(currentShoppingList, shoppingList))
            {
                changed = true;
            }

            activeJob = jobAbbreviation;
            activeSetName = setName;
            currentShoppingList = new Dictionary<uint, uint>(shoppingList);
            currentFullMateriaList = new Dictionary<uint, uint>(fullMateriaList);
            currentSetMelds = orderedMeldsByGearItemId.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
            currentUpgradeSimulationJson = simJson;
            broadcastCopy = new Dictionary<uint, uint>(currentShoppingList);
        }

        if (changed)
        {
            try
            {
                shoppingListChangedEvent.SendMessage(broadcastCopy);
            }
            catch (Exception ex)
            {
                log.Debug(ex, "Error broadcasting VisiBiS.ShoppingListChanged IPC message");
            }
        }
    }

    public bool IsVisiGateAvailable()
    {
        RefreshVisiGateProbeIfStale();
        return cachedVisiGateAvailable;
    }

    public string? GetVisiGateReadinessHeadline()
    {
        RefreshVisiGateProbeIfStale();
        return cachedVisiGateHeadline;
    }

    private void RefreshVisiGateProbeIfStale()
    {
        var now = DateTimeOffset.UtcNow;
        if ((now - lastVisiGateProbeUtc) < IpcProbeInterval)
            return;

        lastVisiGateProbeUtc = now;
        try
        {
            cachedVisiGateAvailable = visiGateApiVersion.InvokeFunc() >= 1;
            if (cachedVisiGateAvailable)
            {
                var text = visiGateReadinessHeadline.InvokeFunc();
                cachedVisiGateHeadline = string.IsNullOrWhiteSpace(text) ? null : text;
            }
            else
            {
                cachedVisiGateHeadline = null;
            }
        }
        catch
        {
            cachedVisiGateAvailable = false;
            cachedVisiGateHeadline = null;
        }
    }

    public bool TryOpenVisiGate()
    {
        try
        {
            visiGateOpenMainWindow.InvokeAction();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool IsAllaganToolsAvailable()
    {
        var now = DateTimeOffset.UtcNow;
        if ((now - lastAllaganProbeUtc) < IpcProbeInterval)
            return cachedAllaganAvailable;

        lastAllaganProbeUtc = now;
        try
        {
            cachedAllaganAvailable = allaganIsInitialized.InvokeFunc();
        }
        catch (IpcError)
        {
            cachedAllaganAvailable = false;
        }
        catch (Exception)
        {
            cachedAllaganAvailable = false;
        }

        return cachedAllaganAvailable;
    }

    public List<AllaganToolsListEntry> GetAllaganToolsLists()
    {
        try
        {
            var raw = allaganGetCraftLists.InvokeFunc();
            if (raw == null || raw.Count == 0)
                return [];

            return raw
                .OrderBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new AllaganToolsListEntry(kv.Key, kv.Value))
                .ToList();
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Could not query Allagan Tools craft lists");
            return [];
        }
    }

    public bool TryCreateAllaganToolsList(
        string listName,
        Dictionary<uint, uint> items,
        bool enableImmediately,
        out string statusMessage)
    {
        if (items.Count == 0)
        {
            statusMessage = "Shopping list is empty — nothing to export.";
            return false;
        }

        try
        {
            var createdKey = allaganAddNewCraftList.InvokeFunc(listName, items);
            if (string.IsNullOrWhiteSpace(createdKey))
            {
                statusMessage = "Allagan Tools did not return a new list key.";
                return false;
            }

            if (enableImmediately)
            {
                try
                {
                    allaganEnableCraftList.InvokeFunc(createdKey);
                }
                catch (Exception ex)
                {
                    log.Debug(ex, "Could not auto-enable Allagan Tools list {Key}", createdKey);
                }
            }

            statusMessage = $"Sent {items.Count} materia type(s) to new Allagan Tools list '{listName}'.";
            return true;
        }
        catch (IpcNotReadyError)
        {
            statusMessage = "Allagan Tools is not installed or not initialized.";
            return false;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to create Allagan Tools list");
            statusMessage = $"Allagan Tools IPC error: {ex.Message}";
            return false;
        }
    }

    public bool TryAppendToAllaganToolsList(
        string listKey,
        string listDisplayName,
        Dictionary<uint, uint> items,
        out string statusMessage)
    {
        if (items.Count == 0)
        {
            statusMessage = "Shopping list is empty — nothing to export.";
            return false;
        }

        try
        {
            var added = 0;
            foreach (var (itemId, qty) in items)
            {
                if (allaganAddItemToCraftList.InvokeFunc(listKey, itemId, qty))
                    added++;
            }

            statusMessage = $"Added {added}/{items.Count} materia type(s) to Allagan Tools list '{listDisplayName}'.";
            return added > 0;
        }
        catch (IpcNotReadyError)
        {
            statusMessage = "Allagan Tools is not installed or not initialized.";
            return false;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to append to Allagan Tools list {Key}", listKey);
            statusMessage = $"Allagan Tools IPC error: {ex.Message}";
            return false;
        }
    }

    private static bool DictionariesEqual(Dictionary<uint, uint> a, Dictionary<uint, uint> b)
    {
        if (a.Count != b.Count)
            return false;

        foreach (var (key, val) in a)
        {
            if (!b.TryGetValue(key, out var other) || other != val)
                return false;
        }

        return true;
    }

    public void Dispose()
    {
        apiVersionProvider.UnregisterFunc();
        activeSetNameProvider.UnregisterFunc();
        activeJobProvider.UnregisterFunc();
        shoppingListProvider.UnregisterFunc();
        fullMateriaListProvider.UnregisterFunc();
        activeSetMeldsProvider.UnregisterFunc();
        upgradeSimulationJsonProvider.UnregisterFunc();
        openMainWindowProvider.UnregisterAction();
    }
}
