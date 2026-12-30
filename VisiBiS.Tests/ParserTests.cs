using System.Net;
using System.Net.Sockets;
using System.Text;
using VisiBiS.Models;
using VisiBiS.Services;
using Xunit;

namespace VisiBiS.Tests;

public sealed class ParserTests
{
    [Fact]
    public void BisLinkParser_ParsesXivGearEmbedShortlinkWithSetIndex()
    {
        var url = "https://xivgear.app/?page=embed%7csl%7c08698620-8f30-42df-b4c8-df525fe78a95&amp;onlySetIndex=2";
        var parsed = BisLinkParser.TryParseUrl(url);

        Assert.NotNull(parsed);
        Assert.Equal(BisLinkProvider.XivGearShortlink, parsed.Provider);
        Assert.Equal("08698620-8f30-42df-b4c8-df525fe78a95", parsed.Identifier);
        Assert.Equal(2, parsed.OnlySetIndex);
    }

    [Fact]
    public void BisLinkParser_ParsesXivGearStaticBisAndEtroEmbed()
    {
        var text = """
            Check out these sets from Icy Veins / Discord:
            <iframe src="https://etro.gg/embed/s/a9955763-c360-47e1-8fac-335f380b5e15"></iframe>
            https://xivgear.app/?page=bis%7Cpld%7Cultimate%7Cfru
            https://xivgear.app/?page=bis|pld|ultimate|fru
            """;

        var links = BisLinkParser.ExtractAllLinks(text);
        Assert.Equal(2, links.Count);
        Assert.Equal(BisLinkProvider.EtroGearset, links[0].Provider);
        Assert.Equal("a9955763-c360-47e1-8fac-335f380b5e15", links[0].Identifier);
        Assert.Equal(BisLinkProvider.XivGearStaticPath, links[1].Provider);
        Assert.Equal("pld/ultimate/fru", links[1].Identifier);
    }

    [Fact]
    public void XivGearParser_ParsesStaticIndexTree()
    {
        const string indexJson = """
            {
              "fileName": "work",
              "type": "dir",
              "children": [
                {
                  "fileName": "pld",
                  "type": "dir",
                  "children": [
                    { "fileName": "current.json", "type": "file", "contentName": "7.5 PLD BiS" },
                    {
                      "fileName": "ultimate",
                      "type": "dir",
                      "children": [
                        { "fileName": "fru.json", "type": "file", "contentName": "FRU Paladin BiS" }
                      ]
                    }
                  ]
                }
              ]
            }
            """;

        var entries = XivGearParser.ParseStaticIndex(indexJson);
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.JobAbbreviation == "PLD" && e.TierCategory == "Current Savage" && e.Link.Identifier == "pld/current");
        Assert.Contains(entries, e => e.JobAbbreviation == "PLD" && e.TierCategory == "Ultimate" && e.Link.Identifier == "pld/ultimate/fru");
    }

    [Fact]
    public void XivGearParser_ParsesFulldataMultiSetWithRelicAndComputedStats()
    {
        const string json = """
            {
              "name": "7.5 PLD BiS",
              "job": "PLD",
              "level": 100,
              "sets": [
                {
                  "name": "2.50 DMU Weapon + Relic Shield",
                  "food": 49240,
                  "computedStats": { "skillspeed": 420, "spellspeed": 420, "gearHaste": 0, "levelStats": { "baseSubStat": 420, "levelDiv": 2780 }, "crit": 3595, "determination": 3050, "dhit": 1392, "hp": 198400 },
                  "items": {
                    "Weapon": { "id": 52299, "materia": [ { "id": 41771, "locked": false }, { "id": 41771, "locked": false } ] },
                    "OffHand": { "id": 51021, "materia": [], "relicStats": { "crit": 128, "determination": 128, "tenacity": 32 } },
                    "Hand": { "id": 49605, "materia": [ { "id": 41772, "locked": false } ] }
                  }
                },
                {
                  "name": "--- Separator ---",
                  "isSeparator": true,
                  "items": {}
                }
              ]
            }
            """;

        var sheet = XivGearParser.ParseSheetJson(json, "https://xivgear.app/?page=bis|pld|current");
        Assert.Equal("7.5 PLD BiS", sheet.Title);
        Assert.Equal("PLD", sheet.JobAbbreviation);
        Assert.Single(sheet.Sets);

        var set = sheet.Sets[0];
        Assert.Equal(49240u, set.FoodItemId);
        Assert.Equal(2.50, set.Stats?.Gcd);
        Assert.Equal(3595, set.Stats?.Crit);
        Assert.Equal(3, set.Items.Count);
        Assert.Equal(GearSlot.Weapon, set.Items[0].Slot);
        Assert.Equal(2, set.Items[0].MateriaItemIds.Count);
        Assert.Equal(128, set.Items[1].RelicStats["crit"]);
        Assert.Equal(GearSlot.Hands, set.Items[2].Slot);
    }

    [Fact]
    public void XivGearParser_ParsesSingleSetShortlinkExport()
    {
        const string json = """
            {
              "name": "2.14 Relic",
              "job": "SAM",
              "level": 100,
              "food": 49240,
              "items": {
                "Weapon": { "id": 52300, "materia": [ 41771, 41772 ] },
                "RingLeft": { "id": 49720, "materia": [ { "id": 41771 } ] }
              }
            }
            """;

        var sheet = XivGearParser.ParseSheetJson(json, "https://xivgear.app/?page=sl|test");
        Assert.Single(sheet.Sets);
        Assert.Equal("2.14 Relic", sheet.Sets[0].Name);
        Assert.Equal(2, sheet.Sets[0].Items.Count);
        Assert.Equal([41771u, 41772u], sheet.Sets[0].Items[0].MateriaItemIds);
    }

    [Fact]
    public void EtroParser_ParsesGearsetAndRingSuffixedMateria()
    {
        const string json = """
            {
              "name": "2.14 Relic BIS",
              "jobAbbrev": "SAM",
              "level": 90,
              "patch": "5.5",
              "head": 32306,
              "fingerL": 32574,
              "fingerR": 32574,
              "materia": {
                "32306": { "1": 26729, "2": 26730 },
                "32574L": { "1": 26729 },
                "32574R": { "1": 26728, "2": 26730 }
              },
              "totalParams": [
                { "name": "CRT", "value": 4010 },
                { "name": "DH", "value": 3086 },
                { "name": "Average Item Level", "value": 530 },
                { "name": "HP", "value": 141705 }
              ]
            }
            """;

        var sheet = EtroParser.ParseGearsetJson(json, "https://etro.gg/gearset/test", resolvedFoodName: "Smoked Chicken", resolvedFoodItemId: 30482);
        Assert.Single(sheet.Sets);
        var set = sheet.Sets[0];
        Assert.Equal(3, set.Items.Count);
        Assert.Equal(30482u, set.FoodItemId);
        Assert.Equal(4010, set.Stats?.Crit);
        Assert.Equal(530, set.Stats?.AverageItemLevel);

        var leftRing = set.Items.Single(i => i.Slot == GearSlot.RingLeft);
        var rightRing = set.Items.Single(i => i.Slot == GearSlot.RingRight);
        Assert.Equal([26729u], leftRing.MateriaItemIds);
        Assert.Equal([26728u, 26730u], rightRing.MateriaItemIds);
    }

    [Fact]
    public void BalanceScraper_ExtractsHeadingsTiersAndDeduplicatesEmbedLinks()
    {
        const string html = """
            <h2 id="set-0">7.5 Savage BiS</h2>
            <iframe src="https://xivgear.app/?page=embed%7cbis%7cpld%7ccurrent&amp;onlySetIndex=0"></iframe>
            <a href="https://xivgear.app/?page=bis|pld|current&amp;onlySetIndex=0">Open</a>
            <h2 id="set-1">Week 1 Prog</h2>
            <a href="https://xivgear.app/?page=bis%7cpld%7cprog">Prog Sheet</a>
            <h2 id="set-2">Ultimates</h2>
            <a href="https://xivgear.app/?page=bis%7cpld%7cultimate%7cfru">FRU</a>
            <a href="https://xivgear.app/?page=bis%7cpld%7cultimate%7ctop">TOP</a>
            """;

        var pld = JobInfo.FindByAbbreviation("PLD")!;
        var entries = BalanceScraper.ParseBisPageHtml(html, pld);

        Assert.Equal(4, entries.Count);
        Assert.Equal("Current Savage", entries[0].TierCategory);
        Assert.Equal("Progression", entries[1].TierCategory);
        Assert.Equal("Ultimate", entries[2].TierCategory);
        Assert.Equal("FRU Ultimate BiS", entries[2].Title);
        Assert.Equal("TOP Ultimate BiS", entries[3].Title);
    }

    [Fact]
    public void JobInfo_CoversAll21CombatJobs()
    {
        Assert.Equal(21, JobInfo.AllCombatJobs.Count);
        Assert.Equal("PLD", JobInfo.FindByClassJobId(1)?.Abbreviation); // Gladiator maps to Paladin
        Assert.Equal("PCT", JobInfo.FindByClassJobId(42)?.Abbreviation);
    }

    [Fact]
    public void MeldSlotEvaluator_DistinguishesGuaranteedAndOvermeldSlotsInOrder()
    {
        // Crafted pentameld: 2 guaranteed slots + 3 overmeld slots
        uint[] expected = [41771, 41772, 41771, 41758, 41758];
        // Player has guaranteed slots swapped (41772 in slot 1, 41771 in slot 2), slot 3 matched, slot 4 wrong, slot 5 empty
        uint[] actual = [41772, 41771, 41771, 41759, 0];

        var details = MeldSlotEvaluator.BuildSlotDetails(expected, guaranteedSlotCount: 2, actual, isOwned: true, isTracking: true);

        Assert.Equal(5, details.Count);

        // Guaranteed slots 1 & 2 (swapped order still counts as matched)
        Assert.False(details[0].IsOvermeld);
        Assert.Equal(1, details[0].SlotNumber);
        Assert.Equal(MeldSlotMatchState.Matched, details[0].MatchState);

        Assert.False(details[1].IsOvermeld);
        Assert.Equal(2, details[1].SlotNumber);
        Assert.Equal(MeldSlotMatchState.Matched, details[1].MatchState);

        // Overmeld #1 (Slot 3): matched
        Assert.True(details[2].IsOvermeld);
        Assert.Equal(1, details[2].OvermeldIndex);
        Assert.Equal(MeldSlotMatchState.Matched, details[2].MatchState);

        // Overmeld #2 (Slot 4): mismatch
        Assert.True(details[3].IsOvermeld);
        Assert.Equal(2, details[3].OvermeldIndex);
        Assert.Equal(MeldSlotMatchState.Mismatch, details[3].MatchState);
        Assert.Equal(41759u, details[3].ActualMateriaItemId);

        // Overmeld #3 (Slot 5): empty
        Assert.True(details[4].IsOvermeld);
        Assert.Equal(3, details[4].OvermeldIndex);
        Assert.Equal(MeldSlotMatchState.Empty, details[4].MatchState);
        Assert.Null(details[4].ActualMateriaItemId);
    }

    [Fact]
    public void ShoppingListExporter_GeneratesTeamcraftUrlTextCsvAndJson()
    {
        var summary = new List<MateriaSummaryItem>
        {
            new() { MateriaItemId = 41771, TotalRequired = 10, GuaranteedSlots = 8, OvermeldSlots = 2, StillNeeded = 6, OwnedInInventory = 2 },
            new() { MateriaItemId = 41772, TotalRequired = 4, GuaranteedSlots = 4, OvermeldSlots = 0, StillNeeded = 2, OwnedInInventory = 5 }, // ToBuy == 0
        };

        string NameOf(uint id) => id == 41771 ? "Savage Aim Materia XII" : "Savage Might Materia XII";

        var toBuyRows = ShoppingListExporter.BuildExportRows(summary, ShoppingListScope.ToBuy, NameOf);
        Assert.Single(toBuyRows);
        Assert.Equal(4, toBuyRows[0].Quantity);

        var fullRows = ShoppingListExporter.BuildExportRows(summary, ShoppingListScope.FullSet, NameOf);
        Assert.Equal(2, fullRows.Count);

        var tcUrl = ShoppingListExporter.ToTeamcraftImportUrl(fullRows);
        Assert.StartsWith("https://ffxivteamcraft.com/import/", tcUrl);
        var b64 = tcUrl["https://ffxivteamcraft.com/import/".Length..];
        var decoded = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(b64));
        Assert.Equal("41771,null,10;41772,null,4", decoded);

        var simpleText = ShoppingListExporter.ToSimpleImportText(toBuyRows);
        Assert.Equal("4x Savage Aim Materia XII", simpleText);

        var csv = ShoppingListExporter.ToCsv(toBuyRows);
        Assert.Contains("41771,\"Savage Aim Materia XII\",4,8,2", csv);

        var json = ShoppingListExporter.ToJson(toBuyRows, "2.50 BiS", "PLD");
        Assert.Contains("\"itemId\": 41771", json);
        Assert.Contains("\"quantity\": 4", json);
    }

    [Fact]
    public void UpgradePriorityCalculator_RanksWeaponOverBodyOverRingAtEqualDelta()
    {
        var (weaponScore, weaponReason) = UpgradePriorityCalculator.CalculatePriority(GearSlot.Weapon, 795, 775, canAffordNow: false);
        var (bodyScore, _) = UpgradePriorityCalculator.CalculatePriority(GearSlot.Body, 790, 770, canAffordNow: false);
        var (headScore, _) = UpgradePriorityCalculator.CalculatePriority(GearSlot.Head, 790, 770, canAffordNow: false);
        var (ringScore, ringReason) = UpgradePriorityCalculator.CalculatePriority(GearSlot.RingLeft, 790, 770, canAffordNow: true);

        Assert.True(weaponScore > bodyScore);
        Assert.True(bodyScore > headScore);
        Assert.True(headScore > ringScore);
        Assert.Contains("+20 iLvl", weaponReason);
        Assert.Contains("Ready to Buy!", ringReason);
    }

    [Fact]
    public void UpgradePriorityCalculator_DefersLongTermRelicBehindImmediateGearUpgrades()
    {
        var emptyAcq = new ItemAcquisitionInfo(AcquisitionKind.RelicQuest, "Relic", null, [], [], null, null, false, null);
        var tomeAcq = new ItemAcquisitionInfo(AcquisitionKind.TomestoneVendor, "Tomes", null, [], [], null, null, false, null);

        var (relicScore, relicReason) = UpgradePriorityCalculator.CalculatePriority(GearSlot.Weapon, 795, 760, canAffordNow: false, isLongTermRelic: true);
        var (bodyScore, bodyReason) = UpgradePriorityCalculator.CalculatePriority(GearSlot.Body, 790, 770, canAffordNow: true, isLongTermRelic: false);

        var ranked = UpgradePriorityCalculator.RankRecommendations(
        [
            new UpgradeRecommendation(0, GearSlot.Weapon, new BisItemSlot { Slot = GearSlot.Weapon, ItemId = 1 }, null, "Relic Axe", 795, 0, 35, relicScore, relicReason, emptyAcq, IsLongTermRelic: true),
            new UpgradeRecommendation(0, GearSlot.Body, new BisItemSlot { Slot = GearSlot.Body, ItemId = 2 }, null, "Tome Chest", 790, 0, 20, bodyScore, bodyReason, tomeAcq, IsLongTermRelic: false),
        ]);

        Assert.Equal(GearSlot.Body, ranked[0].Slot);
        Assert.Equal(1, ranked[0].Rank);
        Assert.Equal(GearSlot.Weapon, ranked[1].Slot);
        Assert.True(ranked[1].IsLongTermRelic);
        Assert.Contains("Long-Term Relic BiS", ranked[1].PriorityReason);
    }

    [Fact]
    public void EvercoldFutureProofing_ParsesDualModeCustomStatsAndLv110BaseSubStat()
    {
        const string json = """
            {
              "name": "8.0 Bastion BiS",
              "job": "BST",
              "level": 110,
              "sets": [
                {
                  "name": "2.48 Evolved Mode Raid BiS",
                  "computedStats": { "skillspeed": 440, "spellspeed": 440, "gearHaste": 0, "levelStats": { "baseSubStat": 440, "levelDiv": 3300 }, "crit": 4200 },
                  "items": {
                    "Body": { "id": 60100, "materia": [ 50001 ], "customStats": { "crit": 180, "determination": 180 } }
                  }
                },
                {
                  "name": "2.50 Reborn Mode Raid BiS",
                  "items": {
                    "Body": { "id": 60100, "materia": [ 50001 ] }
                  }
                }
              ]
            }
            """;

        var sheet = XivGearParser.ParseSheetJson(json, "https://xivgear.app/?page=bis|bst|current");
        Assert.Equal(110, sheet.Level);
        Assert.Equal(2, sheet.Sets.Count);
        Assert.Equal(CombatModeKind.Evolved, sheet.Sets[0].CombatMode);
        Assert.Equal(CombatModeKind.Reborn, sheet.Sets[1].CombatMode);
        Assert.Equal(440, sheet.Sets[0].Stats?.BaseSubStat);
        Assert.Equal(180, sheet.Sets[0].Items[0].RelicStats["crit"]);
    }

    [Fact]
    public void JobInfo_SupportsDynamicRegistrationOfNewExpansionJobs()
    {
        var bastion = new JobInfo(43, "BST", "Bastion", JobRole.Tank, "tanks", JobInfo.ToKebabSlug("Bastion"), "bst");
        var zephyr = new JobInfo(44, "ZPH", "Zephyr", JobRole.PhysicalRanged, "ranged", JobInfo.ToKebabSlug("Zephyr"), "zph");

        JobInfo.RegisterDiscoveredJobs([bastion, zephyr]);
        try
        {
            Assert.NotNull(JobInfo.FindByAbbreviation("BST"));
            Assert.NotNull(JobInfo.FindByClassJobId(44));
            Assert.Equal("https://www.thebalanceffxiv.com/jobs/tanks/bastion/best-in-slot/", JobInfo.FindByAbbreviation("BST")!.BalanceBisUrl);
            Assert.Equal("https://www.thebalanceffxiv.com/jobs/ranged/zephyr/best-in-slot/", JobInfo.FindByAbbreviation("ZPH")!.BalanceBisUrl);
        }
        finally
        {
            // Restore default 21 jobs so sibling tests stay deterministic
            JobInfo.RegisterDiscoveredJobs([]);
        }
    }

    [Theory]
    // Type 16: fixed currency list
    [InlineData(16, 1, 28)]
    [InlineData(16, 2, 33913)]
    [InlineData(16, 4, 33914)]
    [InlineData(16, 6, 41784)]
    [InlineData(16, 7, 41785)]
    [InlineData(16, 45690, 45690)]
    // Types 2 and 4: tomestone rows, or direct item IDs
    [InlineData(2, 1, 28)]
    [InlineData(2, 2, 48)]
    [InlineData(2, 3, 49)]
    [InlineData(2, 45690, 45690)]
    [InlineData(4, 1, 28)]
    [InlineData(4, 2, 48)]
    [InlineData(4, 3, 49)]
    // Any other type: direct item IDs, even when small
    [InlineData(3, 2, 2)]
    [InlineData(0, 1, 1)]
    public void ShopCurrencyResolver_MapsCostToItem(byte useCurrencyType, uint rawCostId, uint expectedItemId)
    {
        var tomestones = new Dictionary<uint, uint> { [1] = 28, [2] = 48, [3] = 49 };
        Assert.Equal(expectedItemId, ShopCurrencyResolver.Resolve(useCurrencyType, rawCostId, tomestones));
    }

    [Theory]
    [InlineData("https://xivgear.app/?page=bis|war|current", null)]
    [InlineData("https://xivgear.app/?page=bis%7Cwar%7Ccurrent&onlySetIndex=3", 3)]
    [InlineData("https://xivgear.app/bis/war/current", null)]
    [InlineData("https://xivgear.app/bis/war/current/", null)]
    [InlineData("https://xivgear.app/bis/war/current?onlySetIndex=3", 3)]
    [InlineData("https://xivgear.app/embed/bis/war/current", null)]
    [InlineData("https://xivgear.app/embed/bis/war/current?onlySetIndex=3", 3)]
    [InlineData("https://xivgear.app/#/bis/war/current", null)]
    [InlineData("https://xivgear.app/#/embed/bis/war/current?onlySetIndex=3", 3)]
    [InlineData("https://xivgear.app/?onlySetIndex=3#/bis/war/current", 3)]
    public void BisLinkParser_ParsesAllXivGearUrlFormatsToTheSameKey(string url, int? expectedSetIndex)
    {
        var parsed = BisLinkParser.TryParseUrl(url);

        Assert.NotNull(parsed);
        Assert.Equal(BisLinkProvider.XivGearStaticPath, parsed.Provider);
        Assert.Equal("war/current", parsed.Identifier);
        Assert.Equal(expectedSetIndex, parsed.OnlySetIndex);

        var canonical = BisLinkParser.TryParseUrl(BisLinkParser.BuildBrowserUrl(parsed));
        Assert.Equal(BisLinkParser.GetDeduplicationKey(canonical!), BisLinkParser.GetDeduplicationKey(parsed));
    }

    [Theory]
    [InlineData("https://xivgear.app/sl/08698620-8f30-42df-b4c8-df525fe78a95")]
    [InlineData("https://xivgear.app/embed/sl/08698620-8f30-42df-b4c8-df525fe78a95")]
    [InlineData("https://xivgear.app/#/sl/08698620-8f30-42df-b4c8-df525fe78a95")]
    public void BisLinkParser_ParsesXivGearShortlinkRoutes(string url)
    {
        var parsed = BisLinkParser.TryParseUrl(url);

        Assert.NotNull(parsed);
        Assert.Equal(BisLinkProvider.XivGearShortlink, parsed.Provider);
        Assert.Equal("08698620-8f30-42df-b4c8-df525fe78a95", parsed.Identifier);
    }

    [Theory]
    [InlineData("https://xivgear.app/")]
    [InlineData("https://xivgear.app/?page=bis")]
    [InlineData("https://xivgear.app/bis")]
    [InlineData("https://xivgear.app/bis/war")]
    [InlineData("https://xivgear.app/#/bis")]
    [InlineData("https://xivgear.app/embed/bis")]
    [InlineData("https://xivgear.app/math/war/current")]
    public void BisLinkParser_IgnoresXivGearLinksWithoutASheet(string url) =>
        Assert.Null(BisLinkParser.TryParseUrl(url));

    [Fact]
    public void BisLinkParser_DeduplicatesOldAndNewXivGearFormats()
    {
        const string html = """
            <a href="https://xivgear.app/?page=bis%7Cwar%7Ccurrent&amp;onlySetIndex=1">Old</a>
            <iframe src="https://xivgear.app/embed/bis/war/current?onlySetIndex=1"></iframe>
            <a href="https://xivgear.app/#/bis/war/current">Whole sheet</a>
            <a href="https://xivgear.app/bis/war/current">Whole sheet</a>
            """;

        var links = BisLinkParser.ExtractAllLinks(html);
        Assert.Equal([1, null], links.Select(l => l.OnlySetIndex));
    }

    [Theory]
    [InlineData("")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\npartial")]
    public async Task BisHttpClient_ReportsStalledServerAsTimeout(string partialResponse)
    {
        using var server = new StallingServer(partialResponse);
        using var client = new BisHttpClient(timeout: TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAsync<TimeoutException>(() =>
            client.GetStringAsync(server.Url, TestContext.Current.CancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\npartial")]
    public async Task BisHttpClient_ReportsCallerCancellationAsCancellation(string partialResponse)
    {
        using var server = new StallingServer(partialResponse);
        using var client = new BisHttpClient(timeout: TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetStringAsync(server.Url, cts.Token)
                .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BisHttpClient_ReturnsContentFromRespondingServer()
    {
        using var server = new StallingServer("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok");
        using var client = new BisHttpClient();

        Assert.Equal("ok", await client.GetStringAsync(server.Url, TestContext.Current.CancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    /// <summary>Local server that sends a fixed response and then keeps the connection open without sending more.</summary>
    private sealed class StallingServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private TcpClient? connection;

        public StallingServer(string response)
        {
            listener.Start();
            _ = ServeAsync(response);
        }

        public string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";

        public void Dispose()
        {
            connection?.Dispose();
            listener.Dispose();
        }

        private async Task ServeAsync(string response)
        {
            connection = await listener.AcceptTcpClientAsync();
            var stream = connection.GetStream();
            _ = await stream.ReadAsync(new byte[4096]);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
        }
    }
}
