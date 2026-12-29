using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using VisiBiS.Models;

namespace VisiBiS.Services;

/// <summary>
/// User-triggered in-game navigation helper for vendor locations:
/// opens the in-game Map with a vendor flag pin and optionally teleports to the nearest attuned Aetheryte.
/// Automatically uses Lifestream IPC if installed, falling back seamlessly to standalone native Telepo.
/// Never executes automatically — strictly runs only in response to an explicit button click.
/// </summary>
public sealed class NavigationService
{
    private readonly IGameGui gameGui;
    private readonly IAetheryteList aetheryteList;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IChatGui chatGui;
    private readonly IPluginLog log;

    // Optional Lifestream IPC subscribers (probed with a 3s throttle to avoid per-frame exceptions)
    private readonly ICallGateSubscriber<bool> lifestreamIsBusy;
    private readonly ICallGateSubscriber<uint, byte, bool> lifestreamTeleport;
    private DateTimeOffset lastLifestreamProbeUtc = DateTimeOffset.MinValue;
    private bool cachedLifestreamAvailable;

    public NavigationService(
        IDalamudPluginInterface pluginInterface,
        IGameGui gameGui,
        IAetheryteList aetheryteList,
        ICondition condition,
        IClientState clientState,
        IChatGui chatGui,
        IPluginLog log)
    {
        this.gameGui = gameGui;
        this.aetheryteList = aetheryteList;
        this.condition = condition;
        this.clientState = clientState;
        this.chatGui = chatGui;
        this.log = log;

        lifestreamIsBusy = pluginInterface.GetIpcSubscriber<bool>("Lifestream.IsBusy");
        lifestreamTeleport = pluginInterface.GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport");
    }

    public bool IsLifestreamAvailable()
    {
        var now = DateTimeOffset.UtcNow;
        if ((now - lastLifestreamProbeUtc) < TimeSpan.FromSeconds(3))
            return cachedLifestreamAvailable;

        lastLifestreamProbeUtc = now;
        try
        {
            _ = lifestreamIsBusy.InvokeFunc();
            cachedLifestreamAvailable = true;
        }
        catch
        {
            cachedLifestreamAvailable = false;
        }

        return cachedLifestreamAvailable;
    }

    public bool CanTeleportTo(VendorLocationInfo? vendor, out string unavailableReason)
    {
        unavailableReason = string.Empty;
        if (!clientState.IsLoggedIn)
        {
            unavailableReason = "Log in to teleport.";
            return false;
        }

        if (vendor?.NearestAetheryteId == null)
        {
            unavailableReason = "No direct Aetheryte found for this vendor's zone — use Flag on Map.";
            return false;
        }

        if (condition[ConditionFlag.InCombat] ||
            condition[ConditionFlag.BoundByDuty] ||
            condition[ConditionFlag.BoundByDuty56] ||
            condition[ConditionFlag.Casting] ||
            condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.OccupiedInCutSceneEvent])
        {
            unavailableReason = "Cannot teleport right now (in combat, duty, casting, or cutscene).";
            return false;
        }

        if (!TryFindAttunedAetheryte(vendor.NearestAetheryteId.Value, out _, out _))
        {
            unavailableReason = $"Aetheryte '{vendor.NearestAetheryteName ?? "destination"}' is not attuned on this character.";
            return false;
        }

        return true;
    }

    public bool FlagVendorOnMap(VendorLocationInfo vendor, string itemName, out string feedback)
    {
        try
        {
            gameGui.OpenMapWithMapLink(vendor.TerritoryId, vendor.MapId, vendor.WorldPosition);

            var chatMsg = new SeStringBuilder()
                .AddText($"[VisiBiS] {itemName}: {vendor.NpcName} — ")
                .Append(SeString.CreateMapLink(vendor.TerritoryId, vendor.MapId, vendor.MapX, vendor.MapY))
                .BuiltString;
            chatGui.Print(chatMsg);

            feedback = $"Flagged {vendor.NpcName} in {vendor.ZoneName} ({vendor.FormattedCoordinates}) on your map.";
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to open map link for vendor {Npc}", vendor.NpcName);
            feedback = $"Could not open map pin: {ex.Message}";
            return false;
        }
    }

    public unsafe bool TeleportAndFlagVendor(VendorLocationInfo vendor, string itemName, out string feedback)
    {
        if (!CanTeleportTo(vendor, out var reason))
        {
            feedback = reason;
            return false;
        }

        if (!TryFindAttunedAetheryte(vendor.NearestAetheryteId!.Value, out var aethId, out var subIndex))
        {
            feedback = "Nearest Aetheryte is not attuned.";
            return false;
        }

        try
        {
            // Always place the vendor flag on the map too so you see the exact NPC pin on arrival
            gameGui.OpenMapWithMapLink(vendor.TerritoryId, vendor.MapId, vendor.WorldPosition);

            var usedLifestream = false;
            var teleported = false;

            // Prefer Lifestream IPC if installed & idle so player's Lifestream/ticket settings are respected
            if (TryTeleportViaLifestream(aethId, subIndex))
            {
                usedLifestream = true;
                teleported = true;
            }
            else
            {
                var telepo = Telepo.Instance();
                if (telepo != null)
                    teleported = telepo->Teleport(aethId, subIndex);
            }

            if (teleported)
            {
                var via = usedLifestream ? " via Lifestream" : string.Empty;
                var chatMsg = new SeStringBuilder()
                    .AddText($"[VisiBiS] Teleporting{via} to {vendor.NearestAetheryteName ?? vendor.ZoneName} for {itemName} ({vendor.NpcName} at ")
                    .Append(SeString.CreateMapLink(vendor.TerritoryId, vendor.MapId, vendor.MapX, vendor.MapY))
                    .AddText(")")
                    .BuiltString;
                chatGui.Print(chatMsg);

                feedback = $"Teleporting{via} to {vendor.NearestAetheryteName ?? vendor.ZoneName} and flagging {vendor.NpcName}.";
                return true;
            }

            feedback = "Teleport request was declined by the game client (try Flag on Map).";
            return false;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Teleport failed for vendor {Npc}", vendor.NpcName);
            feedback = $"Teleport failed: {ex.Message}";
            return false;
        }
    }

    private bool TryTeleportViaLifestream(uint aetheryteId, byte subIndex)
    {
        try
        {
            if (lifestreamIsBusy.InvokeFunc())
                return false;

            return lifestreamTeleport.InvokeFunc(aetheryteId, subIndex);
        }
        catch
        {
            return false;
        }
    }

    private bool TryFindAttunedAetheryte(uint targetAetheryteId, out uint aetheryteId, out byte subIndex)
    {
        for (var i = 0; i < aetheryteList.Length; i++)
        {
            var entry = aetheryteList[i];
            if (entry != null && entry.AetheryteId == targetAetheryteId)
            {
                aetheryteId = entry.AetheryteId;
                subIndex = entry.SubIndex;
                return true;
            }
        }

        aetheryteId = 0;
        subIndex = 0;
        return false;
    }
}
