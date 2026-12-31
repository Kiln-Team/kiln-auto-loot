// SPDX-License-Identifier: MIT
// 0.2.41: planted crops whose early growth stages share templates with wild plants of the world (coffee, hazelnut,
// pumpkin, algae, ginger, taro, shiitake, ...) are left to grow in or near a base until their last stage, on both
// the container and pickup paths, while remaining wild plants away from any base. Crop stages standing inside a
// Flame Altar base are also left standing by tree felling.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;
using KilnAutoLoot.Offline.LootServerTests;
using KilnAutoLoot.Server;
using Xunit;
using Texts = KilnAutoLoot.Core.Texts;

namespace KilnAutoLoot.Offline;

public sealed class GrowingCropTests
{
    private const uint Twigs = 1, PlantFibre = 3, Apple = 6, Flint = 7;

    private static readonly string[] RefillTreeComps =
    [
        "CheckPlayerInRange", "ClientInteractionOffer", "Destructible", "InteractionLock", "InteractionLootRefill",
        "InteractionOfferRuntime", "Inventory", "InventorySetup", "UpgradeAnimation",
    ];

    private static readonly Dictionary<string, string> Wood = new() { ["MiningNode.resourceType"] = "Wood" };

    private static (TemplateFacts CoffeeSeed, TemplateFacts CoffeeA, TemplateFacts CoffeeB, TemplateFacts CoffeeC,
        TemplateFacts CoffeeD, TemplateFacts CoffeePlant,
        TemplateFacts PumpkinSeed, TemplateFacts PumpkinA, TemplateFacts PumpkinB, TemplateFacts PumpkinC,
        TemplateFacts PumpkinPlant,
        TemplateFacts AlgaeSeed, TemplateFacts AlgaeB, TemplateFacts AlgaeD, TemplateFacts AlgaePlant,
        TemplateFacts WildBush, TemplateFacts AltarStage, TemplateFacts Altar) SampleWorld()
    {
        var coffeeSeed = Facts.T("T6_Plant_Growth_Coffee_Seedling_0", Facts.Crop, yield: [Twigs]);
        var coffeeA = Facts.T("Scatter_Loot_Wetlands_Coffeetree_a_noharvest_InstantLoot", Facts.Bush, yield: [Twigs]);
        var coffeeB = Facts.T("Scatter_Loot_Wetlands_Coffeetree_b_noharvest_InstantLoot", Facts.Bush, yield: [Twigs]);
        var coffeeC = Facts.T("Scatter_Loot_Wetland_Coffeetree_c_noharvest", ["Destructible", "MiningNode"], Wood);
        var coffeeD = Facts.T("Scatter_Loot_Wetland_Coffeetree_d_fruits_harvest_Playerplanted_Refill", RefillTreeComps);
        var coffeePlant = Facts.T("T6_Plant_Growth_Coffee", ["Growth", "Upgrade"],
            new() { ["Upgrade.stages"] = string.Join(",", coffeeSeed.Guid, coffeeA.Guid, coffeeB.Guid, coffeeC.Guid, coffeeD.Guid) });

        var pumpkinSeed = Facts.T("_T5_Plant_Growth_Pumpkin_Seedling_0", Facts.Crop, yield: [Apple]);
        var pumpkinA = Facts.T("Scatter_Loot_coldheights_Pumpkin_01a", Facts.Pickup, yield: [Apple]);
        var pumpkinB = Facts.T("Scatter_Loot_coldheights_Pumpkin_01b", Facts.Pickup, yield: [Apple]);
        var pumpkinC = Facts.T("Scatter_Loot_coldheights_Pumpkin_01c", Facts.Pickup, yield: [Apple]);
        var pumpkinPlant = Facts.T("T5_Plant_Growth_ColdHeights_Pumpkin", ["Growth", "Upgrade"],
            new() { ["Upgrade.stages"] = string.Join(",", pumpkinSeed.Guid, pumpkinA.Guid, pumpkinB.Guid, pumpkinC.Guid) });

        var algaeSeed = Facts.T("T6_Plant_Growth_Algae_Seedling_0", Facts.Crop, yield: [PlantFibre]);
        var algaeB = Facts.T("Scatter_Loot_Wetland_Algae_01_b_AlgaeBuds", Facts.Bush, yield: [PlantFibre]);
        var algaeD = Facts.T("Scatter_Loot_Wetland_Algae_01_d_AlgaeBuds", Facts.Bush, yield: [PlantFibre]);
        var algaePlant = Facts.T("T6_Plant_Growth_Algae", ["Growth", "Upgrade"],
            new() { ["Upgrade.stages"] = string.Join(",", algaeSeed.Guid, algaeB.Guid, algaeD.Guid) });

        var wildBush = Facts.T("Scatter_Loot_Grassland_Berrybush_01", Facts.Bush, yield: [PlantFibre]);
        var altarStage = Facts.T("Scatter_Loot_Altar_Ember_b", Facts.Bush, yield: [Flint]);
        var altar = Facts.T("Home_Base_FlameAltar", ["Upgrade"], new() { ["Upgrade.stages"] = string.Join(",", altarStage.Guid, wildBush.Guid) });

        return (coffeeSeed, coffeeA, coffeeB, coffeeC, coffeeD, coffeePlant,
            pumpkinSeed, pumpkinA, pumpkinB, pumpkinC, pumpkinPlant,
            algaeSeed, algaeB, algaeD, algaePlant,
            wildBush, altarStage, altar);
    }

    private static Classification ClassifySample(out (TemplateFacts CoffeeSeed, TemplateFacts CoffeeA, TemplateFacts CoffeeB, TemplateFacts CoffeeC,
        TemplateFacts CoffeeD, TemplateFacts CoffeePlant,
        TemplateFacts PumpkinSeed, TemplateFacts PumpkinA, TemplateFacts PumpkinB, TemplateFacts PumpkinC,
        TemplateFacts PumpkinPlant,
        TemplateFacts AlgaeSeed, TemplateFacts AlgaeB, TemplateFacts AlgaeD, TemplateFacts AlgaePlant,
        TemplateFacts WildBush, TemplateFacts AltarStage, TemplateFacts Altar) w)
    {
        w = SampleWorld();
        return Facts.Run(
        [
            w.CoffeeSeed, w.CoffeeA, w.CoffeeB, w.CoffeeC, w.CoffeeD, w.CoffeePlant,
            w.PumpkinSeed, w.PumpkinA, w.PumpkinB, w.PumpkinC, w.PumpkinPlant,
            w.AlgaeSeed, w.AlgaeB, w.AlgaeD, w.AlgaePlant,
            w.WildBush, w.AltarStage, w.Altar,
        ]);
    }

    private static void SetNearBase(LoopRig rig, bool near) =>
        rig.Game.PlayerList[0] = rig.Game.PlayerList[0] with { NearBase = near };

    private static bool Took(LoopRig rig, FakeEntity e) => rig.Game.Loots.Any(l => l.Host == e.Id);

    // ---------------------------------------------------------------- Core: classification, table & dump

    [Fact]
    public void Early_world_named_stages_are_growing_and_last_stages_including_refill_are_grown_only()
    {
        var c = ClassifySample(out var w);

        // Early world-named stages on both plant and pickup paths carry Growing beside Grown
        Assert.Equal((Group.Plant, TemplateFlags.Grown | TemplateFlags.Growing), (Facts.Rule(c, w.CoffeeA)?.Group, Facts.Rule(c, w.CoffeeA)?.Flags));
        Assert.Equal((Group.Plant, TemplateFlags.Grown | TemplateFlags.Growing), (Facts.Rule(c, w.CoffeeB)?.Group, Facts.Rule(c, w.CoffeeB)?.Flags));
        Assert.Equal((Group.Ground, TemplateFlags.Grown | TemplateFlags.Growing), (Facts.Rule(c, w.PumpkinA)?.Group, Facts.Rule(c, w.PumpkinA)?.Flags));
        Assert.Equal((Group.Ground, TemplateFlags.Grown | TemplateFlags.Growing), (Facts.Rule(c, w.PumpkinB)?.Group, Facts.Rule(c, w.PumpkinB)?.Flags));
        Assert.Equal((Group.Plant, TemplateFlags.Grown | TemplateFlags.Growing), (Facts.Rule(c, w.AlgaeB)?.Group, Facts.Rule(c, w.AlgaeB)?.Flags));

        // Last stages are Grown only (and Refill for refilling trees), never Growing
        Assert.Equal((Group.Plant, TemplateFlags.Grown | TemplateFlags.Refill), (Facts.Rule(c, w.CoffeeD)?.Group, Facts.Rule(c, w.CoffeeD)?.Flags));
        Assert.Equal((Group.Ground, TemplateFlags.Grown), (Facts.Rule(c, w.PumpkinC)?.Group, Facts.Rule(c, w.PumpkinC)?.Flags));
        Assert.Equal((Group.Plant, TemplateFlags.Grown), (Facts.Rule(c, w.AlgaeD)?.Group, Facts.Rule(c, w.AlgaeD)?.Flags));

        // Flame altar stage lists do not count; wild plants not in any crop list get neither flag
        Assert.Equal(TemplateFlags.None, Facts.Rule(c, w.AltarStage)?.Flags);
        Assert.Equal(TemplateFlags.None, Facts.Rule(c, w.WildBush)?.Flags);
        Assert.Null(Facts.Rule(c, w.CoffeeSeed));

        // TemplateTable.Parse and ClassificationDump know the growing flag
        var dump = ClassificationDump.Flags(TemplateFlags.Grown | TemplateFlags.Growing);
        Assert.Equal("grown,growing", dump);
        var parsed = TemplateTable.Parse(new StringReader(
            $"{w.CoffeeA.Guid}\tplant\t{dump}\t{w.CoffeeA.Name}\t1\n" +
            $"{w.PumpkinC.Guid}\tground\tgrown\t{w.PumpkinC.Name}\t6\n"));
        Assert.True(parsed.TryGet(w.CoffeeA.Guid, out var ca));
        Assert.Equal(TemplateFlags.Grown | TemplateFlags.Growing, ca.Flags);
        Assert.True(parsed.TryGet(w.PumpkinC.Guid, out var pc));
        Assert.Equal(TemplateFlags.Grown, pc.Flags);

        // Shared LoopRig fixtures parse the growing flag too
        var fixtures = TemplateTable.Parse(new StringReader(LoopRig.TemplatesText));
        Assert.True(fixtures.TryGet(LoopRig.YoungCoffee, out var yc) && yc.Flags == (TemplateFlags.Grown | TemplateFlags.Growing));
        Assert.True(fixtures.TryGet(LoopRig.YoungPumpkin, out var yp) && yp.Flags == (TemplateFlags.Grown | TemplateFlags.Growing));
    }

    [Fact]
    public void A_stage_that_is_last_in_one_crop_and_early_in_another_counts_as_ripe()
    {
        var seed = Facts.T("T1_Plant_Growth_Short_Seedling_0", Facts.Crop);
        var shared = Facts.T("Scatter_Loot_Shared_Stage_b", Facts.Bush, yield: [PlantFibre]);
        var earlyOnly = Facts.T("Scatter_Loot_Early_Stage_a", Facts.Bush, yield: [PlantFibre]);
        var tallLast = Facts.T("Scatter_Loot_Tall_Stage_c", Facts.Bush, yield: [PlantFibre]);
        var shortCrop = Facts.T("T1_Plant_Growth_Short", ["Growth", "Upgrade"],
            new() { ["Upgrade.stages"] = string.Join(",", seed.Guid, earlyOnly.Guid, shared.Guid) });
        var tallCrop = Facts.T("T1_Plant_Growth_Tall", ["Growth", "Upgrade"],
            new() { ["Upgrade.stages"] = string.Join(",", seed.Guid, shared.Guid, tallLast.Guid) });

        var templates = new[] { seed, earlyOnly, shared, tallLast, shortCrop, tallCrop };
        var growing = CropRules.GrowingStages(templates);
        Assert.Contains(earlyOnly.Guid, growing);
        Assert.DoesNotContain(shared.Guid, growing);
        Assert.DoesNotContain(tallLast.Guid, growing);

        var c = Facts.Run(templates);
        Assert.Equal(TemplateFlags.Grown | TemplateFlags.Growing, Facts.Rule(c, earlyOnly)?.Flags);
        Assert.Equal(TemplateFlags.Grown, Facts.Rule(c, shared)?.Flags);
        Assert.Equal(TemplateFlags.Grown, Facts.Rule(c, tallLast)?.Flags);
    }

    // ---------------------------------------------------------------- Decide

    [Fact]
    public void Decide_leaves_growing_stages_in_or_near_a_base_regardless_of_switches_radius_only_mode_or_focus()
    {
        var earlyPlant = new TemplateRule(Guid.NewGuid(), Group.Plant, TemplateFlags.Grown | TemplateFlags.Growing,
            "Scatter_Loot_Wetlands_Coffeetree_a_noharvest_InstantLoot", [Twigs]);
        var earlyPickup = new TemplateRule(Guid.NewGuid(), Group.Ground, TemplateFlags.Grown | TemplateFlags.Growing,
            "Scatter_Loot_coldheights_Pumpkin_01a", [Apple]);
        var ripePlant = new TemplateRule(Guid.NewGuid(), Group.Plant, TemplateFlags.Grown,
            "Scatter_Loot_Wetland_Algae_01_d_AlgaeBuds", [PlantFibre]);
        var refillTree = new TemplateRule(Guid.NewGuid(), Group.Plant, TemplateFlags.Grown | TemplateFlags.Refill,
            "Scatter_Loot_Wetland_Coffeetree_d_fruits_harvest_Playerplanted_Refill", []);

        var allOn = new PersonalSettings
        {
            Plants = true, GroundLoot = true, Crops = true, CropsInBase = true, LootSkippedInBase = true,
            Radius = 50, PlantsRadius = 50, GroundRadius = 50, CropsRadius = 50,
        };
        var skipNone = ItemFilter.SkipOnly(Fixtures.Ignore(""));
        var onlyAll = new ItemFilter(FilterMode.Only, Fixtures.Ignore(""), Fixtures.Ignore("=Material_T1_Twigs, =Food_Apple"), 0);
        var focusTwigs = new ItemFilter(FilterMode.Skip, Fixtures.Ignore(""), null, Twigs);
        var focusApple = new ItemFilter(FilterMode.Skip, Fixtures.Ignore(""), null, Apple);

        // Near base or in altar base: left alone on both paths, with any filter or radius
        foreach (var (inBase, inAltar) in new[] { (true, false), (false, true), (true, true) })
        {
            foreach (var filter in new[] { skipNone, onlyAll, focusTwigs })
                Assert.Equal(Verdict.StillGrowing, LootRules.Decide(earlyPlant, true, 1f, allOn, filter, out _, inBase, inAltarBase: inAltar));
            foreach (var filter in new[] { skipNone, onlyAll, focusApple })
                Assert.Equal(Verdict.StillGrowing, LootRules.Decide(earlyPickup, false, 1f, allOn, filter, out _, inBase, inAltarBase: inAltar));
            // Even beyond radius or with switches off, StillGrowing holds in a base
            Assert.Equal(Verdict.StillGrowing, LootRules.Decide(earlyPlant, true, 1e6f, allOn, skipNone, out _, inBase, inAltarBase: inAltar));
        }

        // Last stages (including Refill) are still allowed in a base
        Assert.Equal(Verdict.Allowed, LootRules.Decide(ripePlant, true, 1f, allOn, skipNone, out _, inBase: true));
        Assert.Equal(Verdict.Allowed, LootRules.Decide(refillTree, true, 1f, allOn, skipNone, out _, inBase: true));

        // Away from any base: early stages are wild plants and taken normally
        Assert.Equal(Verdict.Allowed, LootRules.Decide(earlyPlant, true, 1f, allOn, skipNone, out _, inBase: false, inAltarBase: false));
        Assert.Equal(Verdict.Allowed, LootRules.Decide(earlyPickup, false, 1f, allOn, skipNone, out _, inBase: false, inAltarBase: false));
    }

    // ---------------------------------------------------------------- LootLoop

    [Fact]
    public void Loop_leaves_early_stages_near_a_base_on_both_paths_even_with_only_mode_and_gather_focus()
    {
        var c = ClassifySample(out var w);
        var table = TemplateTable.FromRules(c.Templates);

        foreach (var setup in new Action<LoopRig>[]
        {
            _ => { },
            rig => rig.Loop.SetPersonal(rig.Player, new PersonalSettings
            {
                OpenDelay = 0, CropsInBase = true, ItemFilter = FilterMode.Only,
                OnlyList = "=Material_T1_Twigs, =Food_Apple",
            }),
            rig =>
            {
                rig.Loop.TookByHand(rig.Player, Twigs);
                rig.Loop.Command(rig.Player, CommandKind.ToggleFocus);
            },
            rig =>
            {
                rig.Loop.TookByHand(rig.Player, Apple);
                rig.Loop.Command(rig.Player, CommandKind.ToggleFocus);
            },
        })
        {
            var rig = new LoopRig(s => { s.OpenDelay = 0; s.CropsInBase = true; s.Plants = true; s.GroundLoot = true; }, templates: table);
            SetNearBase(rig, true);
            setup(rig);

            var youngCoffee = rig.Game.Add(w.CoffeeA.Guid, 3, LoopRig.OfferInv);
            youngCoffee.Offer = new Offer(true, false, 1);
            var youngPumpkin = rig.Game.Add(w.PumpkinA.Guid, 4, [LootLoop.OfferComponent], pickupItem: Apple);
            youngPumpkin.Offer = new Offer(true, false, 2);

            rig.ScanFor(2000);

            Assert.False(Took(rig, youngCoffee));
            Assert.False(Took(rig, youngPumpkin));
            Assert.Empty(rig.Game.Interacts);
            Assert.True(rig.Loop.Counters.StillGrowing > 0);
            Assert.Equal(0, rig.Game.AltarBaseChecks);   // NearBase already decided: no altar query needed
        }
    }

    [Fact]
    public void Loop_takes_last_stages_including_refill_trees_and_takes_early_stages_away_from_bases()
    {
        var c = ClassifySample(out var w);
        var table = TemplateTable.FromRules(c.Templates);
        var rig = new LoopRig(s => { s.OpenDelay = 0; s.CropsInBase = true; s.Plants = true; s.GroundLoot = true; }, templates: table);
        SetNearBase(rig, true);

        var youngCoffee = rig.Game.Add(w.CoffeeA.Guid, 2, LoopRig.OfferInv);
        var youngPumpkin = rig.Game.Add(w.PumpkinA.Guid, 2.5, [LootLoop.OfferComponent], pickupItem: Apple);
        var ripeAlgae = rig.Game.Add(w.AlgaeD.Guid, 3, LoopRig.OfferInv);
        var ripePumpkin = rig.Game.Add(w.PumpkinC.Guid, 4, [LootLoop.OfferComponent], pickupItem: Apple);
        var ripeCoffee = rig.Game.Add(w.CoffeeD.Guid, 5, LoopRig.OfferInv);
        ripeCoffee.Offer = new Offer(true, false, 5);
        ripeCoffee.Slots = [new ContainerSlot(1, Apple, 3)];

        rig.ScanFor(1000);

        // In base: early stages stay, all last stages (normal plant, pickup, and Refill tree) are taken
        Assert.False(Took(rig, youngCoffee));
        Assert.False(Took(rig, youngPumpkin));
        Assert.True(Took(rig, ripeAlgae));
        Assert.True(Took(rig, ripePumpkin));
        Assert.True(Took(rig, ripeCoffee));

        // Away from any base: the same early templates are wild plants and are taken on both paths
        SetNearBase(rig, false);
        rig.ScanFor(1000);
        Assert.True(Took(rig, youngCoffee));
        Assert.True(Took(rig, youngPumpkin));
    }

    [Fact]
    public void Loop_leaves_growing_plants_inside_an_altar_base_when_player_stands_outside()
    {
        var c = ClassifySample(out var w);
        var table = TemplateTable.FromRules(c.Templates);
        var rig = new LoopRig(s => { s.OpenDelay = 0; s.Radius = 30; s.Plants = true; s.GroundLoot = true; s.CropsInBase = true; }, templates: table);
        // Player at x=0 with NearBase=false; active altar covers [5, 15], abandoned altar covers [18, 22]
        rig.Game.AddAltarBase(10, 0, 0, half: 5f, abandoned: false);
        rig.Game.AddAltarBase(20, 0, 0, half: 2f, abandoned: true);
        SetNearBase(rig, false);

        var coffeeIn = rig.Game.Add(w.CoffeeA.Guid, 10, LoopRig.OfferInv);
        var pumpkinIn = rig.Game.Add(w.PumpkinA.Guid, 11, [LootLoop.OfferComponent], pickupItem: Apple);
        var coffeeOut = rig.Game.Add(w.CoffeeA.Guid, 2, LoopRig.OfferInv);
        var pumpkinOut = rig.Game.Add(w.PumpkinA.Guid, 3, [LootLoop.OfferComponent], pickupItem: Apple);
        var coffeeAbandoned = rig.Game.Add(w.CoffeeA.Guid, 20, LoopRig.OfferInv);

        rig.ScanFor(1000);

        Assert.False(Took(rig, coffeeIn));
        Assert.False(Took(rig, pumpkinIn));
        Assert.True(Took(rig, coffeeOut));
        Assert.True(Took(rig, pumpkinOut));
        Assert.True(Took(rig, coffeeAbandoned));

        // Non-growing templates never pay for InAltarBase checks
        var wildRig = new LoopRig(s => { s.OpenDelay = 0; s.Radius = 30; }, templates: table);
        wildRig.Game.AddAltarBase(10, 0, 0, half: 5f, abandoned: false);
        SetNearBase(wildRig, false);
        wildRig.Game.Add(w.WildBush.Guid, 10, LoopRig.OfferInv);
        wildRig.Game.Add(w.PumpkinC.Guid, 10, [LootLoop.OfferComponent], pickupItem: Apple);
        wildRig.ScanAfter(100);
        Assert.Equal(0, wildRig.Game.AltarBaseChecks);
    }

    [Fact]
    public void Loop_looks_at_a_growing_plant_again_after_it_grows_into_its_last_stage()
    {
        var c = ClassifySample(out var w);
        var table = TemplateTable.FromRules(c.Templates);
        var rig = new LoopRig(s => { s.OpenDelay = 0; s.CropsInBase = true; }, templates: table);
        SetNearBase(rig, true);

        // Container path: early stage seen for several seconds, never marked harvested -> grows (reused id) -> taken
        var algae = rig.Game.Add(w.AlgaeB.Guid, 3, LoopRig.OfferInv);
        // Pickup path: early stage seen for several seconds, never marked taken/stuck -> grows (reused id) -> taken
        var pumpkin = rig.Game.Add(w.PumpkinA.Guid, 4, [LootLoop.OfferComponent], pickupItem: Apple);
        // In-place upgrade without SpawnStamp change or NotifyEntityChanged: re-inspected once its cache window elapses
        var inPlace = rig.Game.Add(w.AlgaeB.Guid, 5, LoopRig.OfferInv);

        rig.ScanFor(4000);   // past PickupTracker.StuckMs (3000 ms) and VisitTable delays
        Assert.Empty(rig.Game.Loots);
        Assert.Equal(0, rig.Loop.Counters.AlreadyHarvested);
        Assert.Equal(0, rig.Loop.Counters.PickupWaits);

        // Algae and pumpkin grow into their last stages under reused entity ids (new SpawnStamp)
        var ripeAlgae = rig.Game.Reuse(algae.Id, w.AlgaeD.Guid, 3, LoopRig.OfferInv);
        var ripePumpkin = rig.Game.Reuse(pumpkin.Id, w.PumpkinC.Guid, 4, [LootLoop.OfferComponent], pickupItem: Apple);
        rig.ScanAfter(100);
        Assert.True(Took(rig, ripeAlgae));
        Assert.True(Took(rig, ripePumpkin));

        // In-place template swap (same EntityId, same SpawnStamp, no NotifyEntityChanged): picked up after re-inspect
        inPlace.Template = w.AlgaeD.Guid;
        rig.ScanAfter(LootLoop.UnknownAgainMs + LootLoop.UnknownSpreadMs);
        Assert.True(Took(rig, inPlace));
    }

    // ---------------------------------------------------------------- /autoloot near, counter log & Texts

    [Fact]
    public void Near_report_and_counter_log_explain_growing_plants_left_until_ripe()
    {
        var c = ClassifySample(out var w);
        var table = TemplateTable.FromRules(c.Templates);
        var rig = new LoopRig(
            s => { s.OpenDelay = 0; s.CropsInBase = true; },
            server: new ServerSettings { CounterLog = true },
            templates: table);
        SetNearBase(rig, true);

        var youngCoffee = rig.Game.Add(w.CoffeeA.Guid, 3, LoopRig.OfferInv);
        rig.Game.TemplateNames[w.CoffeeA.Guid] = w.CoffeeA.Name;
        var youngPumpkin = rig.Game.Add(w.PumpkinA.Guid, 4, [LootLoop.OfferComponent], pickupItem: Apple);
        rig.Game.TemplateNames[w.PumpkinA.Guid] = w.PumpkinA.Name;

        List<string>? log = null, chat = null;
        var report = NearReport.Around(rig.Game, rig.Player, new WorldPosition(0, 0, 0), 15, [],
            (l, ch) => { log = l.ToList(); chat = ch.ToList(); });
        rig.Loop.Explain(report);
        rig.ScanAfter(100);

        Assert.NotNull(log);
        Assert.Contains("still growing: left until it is ripe", Assert.Single(log!, l => l.StartsWith($"near: {youngCoffee.Id} ", StringComparison.Ordinal)));
        Assert.Contains("still growing: left until it is ripe", Assert.Single(log!, l => l.StartsWith($"near: {youngPumpkin.Id} ", StringComparison.Ordinal)));
        Assert.Contains(chat!, l => l.Contains(w.CoffeeA.Name) && l.Contains("still growing: left until it is ripe"));
        Assert.Contains(chat!, l => l.Contains(w.PumpkinA.Name) && l.Contains("still growing: left until it is ripe"));

        // Counter and counter-log lines (once per template, not duplicated on later scans)
        rig.ScanFor(500);
        Assert.True(rig.Loop.Counters.StillGrowing >= 2);
        Assert.Contains("stillGrowing=", rig.Loop.Counters.CountersLine());
        Assert.Single(rig.CounterLines, l => l.Contains(w.CoffeeA.Name) && l.Contains("still growing: left until it is ripe"));
        Assert.Single(rig.CounterLines, l => l.Contains(w.PumpkinA.Name) && l.Contains("still growing: left until it is ripe"));
        Assert.DoesNotContain(rig.KeyLines, l => l.Contains("still growing: left until it is ripe"));

        // Help text mentions growing plants in both English and German
        Assert.Contains("still growing", Texts.Help("cropsInBase", german: false), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("wachsen", Texts.Help("cropsInBase", german: true), StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- Point 7: smashing crop stages in a base

    private sealed class FakeSmashWorld : ISmashWorld
    {
        public readonly List<SmashTarget> Entities = [];
        public readonly List<(EntityId Player, EntityId Target, SmashKind Kind)> Hits = [];
        public bool SaveZone { get; set; }
        public bool BuildZone { get; set; }
        public readonly List<(WorldPosition Center, float Half)> AltarBases = [];
        public int InAltarBaseCalls;
        private uint _nextId = 200;

        public EntityId Add(Guid template, double x)
        {
            var id = _nextId++;
            var e = new EntityId(id);
            Entities.Add(new SmashTarget(e, template, 1, new WorldPosition(x, 0, 0), id));
            return e;
        }

        public bool InAltarBase(WorldPosition at)
        {
            InAltarBaseCalls++;
            return AltarBases.Any(b =>
                Math.Abs(at.X - b.Center.X) <= b.Half && Math.Abs(at.Y - b.Center.Y) <= b.Half && Math.Abs(at.Z - b.Center.Z) <= b.Half);
        }

        public IReadOnlyList<EntityId> Candidates() => Entities.Select(t => t.Entity).ToList();
        public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius) =>
            candidates.Where(id => PositionOf(id) is { } p && p.DistanceTo(at) <= radius).ToList();
        public SmashTarget? Inspect(EntityId entity) => Entities.FirstOrDefault(t => t.Entity == entity) is { Entity.IsNone: false } found ? found : null;
        public long SpawnStamp(EntityId entity) => Inspect(entity)?.Stamp ?? 0;
        public WorldPosition? PositionOf(EntityId entity) => Inspect(entity)?.Position;
        public bool InSaveZone(EntityId player) => SaveZone;
        public bool NearBuildZone(EntityId player) => BuildZone;
        public void Hit(EntityId player, in SmashTarget target, SmashKind kind) => Hits.Add((player, target.Entity, kind));
        public bool SightAvailable => true;
        public Sight LineOfSight(EntityId player, EntityId target, double toHeight) => Sight.Visible;
    }

    [Fact]
    public void Smash_leaves_crop_stages_standing_inside_an_altar_base_even_when_player_is_outside_build_zone()
    {
        var hazelB = Facts.T("Scatter_Loot_DeepForest_Hazelnut_bush_b_noharvest", ["Destructible", "MiningNode"], Wood);
        var coffeeC = Facts.T("Scatter_Loot_Wetland_Coffeetree_c_noharvest", ["Destructible", "MiningNode"], Wood);
        var elderE = Facts.T("Scatter_Loot_Grassland_Above_Bush_04_blooming_e_axe", ["Destructible", "MiningNode"], Wood);
        var steppeD = Facts.T("Scatter_Loot_Steppes_Bush_02_twigs_d_axe", ["Destructible", "MiningNode"], Wood);
        var wildTree = Facts.T("Scatter_Loot_DeepForest_Above_WildOnly_Tree_01", ["Destructible", "MiningNode"], Wood);

        var hazelPlant = Facts.T("T2_Plant_Growth_Hazelnut_bush", ["Growth", "Upgrade"],
            new() { ["Upgrade.stages"] = string.Join(",", hazelB.Guid, Facts.G()) });
        var coffeePlant = Facts.T("T6_Plant_Growth_Coffee", ["Growth", "Upgrade"],
            new() { ["Upgrade.stages"] = string.Join(",", coffeeC.Guid, Facts.G()) });
        var elderPlant = Facts.T("T2_Plant_Growth_Elderberry_bush", ["Growth", "Upgrade"],
            new() { ["Upgrade.stages"] = string.Join(",", elderE.Guid, Facts.G()) });
        var steppePlant = Facts.T("T3_Plant_Growth_Steppes_bush_02", ["Growth", "Upgrade"],
            new() { ["Upgrade.stages"] = string.Join(",", Facts.G(), steppeD.Guid) });

        var c = Facts.Run([hazelB, coffeeC, elderE, steppeD, wildTree, hazelPlant, coffeePlant, elderPlant, steppePlant]);
        var data = new Data();
        data.Fill(c);

        Assert.Equal(SmashKind.Tree, c.Smash[hazelB.Guid]);
        Assert.Equal(SmashKind.Tree, c.Smash[coffeeC.Guid]);
        Assert.Equal(SmashKind.Tree, c.Smash[elderE.Guid]);
        Assert.Equal(SmashKind.Tree, c.Smash[steppeD.Guid]);
        Assert.True(data.Smash.IsCropStage(hazelB.Guid));
        Assert.True(data.Smash.IsCropStage(coffeeC.Guid));
        Assert.True(data.Smash.IsCropStage(elderE.Guid));
        Assert.True(data.Smash.IsCropStage(steppeD.Guid));
        Assert.False(data.Smash.IsCropStage(wildTree.Guid));

        long now = 1_000_000;
        var world = new FakeSmashWorld();
        // Player stands at x=0 outside SaveZone and BuildZone; active Flame Altar covers [5, 15]
        world.AltarBases.Add((new WorldPosition(10, 0, 0), 5f));
        var hazelIn = world.Add(hazelB.Guid, 8);
        var coffeeIn = world.Add(coffeeC.Guid, 9);
        var elderIn = world.Add(elderE.Guid, 10);
        var steppeIn = world.Add(steppeD.Guid, 11);
        var hazelOut = world.Add(hazelB.Guid, 2);

        var notes = new List<(Guid? Template, string Why)>();
        var smash = new KilnAutoLoot.Server.Smash(data, world, () => now, () => data.Smash, () => 0L);
        smash.Skipped = (_, tpl, why) => notes.Add((tpl, why));

        var settings = new PersonalSettings { Radius = 25, Smash = true, FellTrees = true, LootSkippedInBase = true };
        smash.BeginStep(1);
        smash.Run(new EntityId(1), new WorldPosition(0, 0, 0), settings, new ServerLimits());

        // Inside the altar base, all four crop stages are left standing; outside, the wild hazelnut bush is still felled
        Assert.DoesNotContain(world.Hits, h => h.Target == hazelIn);
        Assert.DoesNotContain(world.Hits, h => h.Target == coffeeIn);
        Assert.DoesNotContain(world.Hits, h => h.Target == elderIn);
        Assert.DoesNotContain(world.Hits, h => h.Target == steppeIn);
        Assert.Contains(world.Hits, h => h.Target == hazelOut);
        Assert.Equal(4, notes.Count);

        // Non-crop smash targets do zero InAltarBase checks
        world.Entities.Clear();
        world.Hits.Clear();
        world.InAltarBaseCalls = 0;
        var wild = world.Add(wildTree.Guid, 10);
        now += 2000;
        smash.BeginStep(1);
        smash.Run(new EntityId(1), new WorldPosition(0, 0, 0), settings, new ServerLimits());
        Assert.Contains(world.Hits, h => h.Target == wild);
        Assert.Equal(0, world.InAltarBaseCalls);
    }
}
