// SPDX-License-Identifier: MIT
// Red-first standing-player step-cost regression tests (3 standing players, 12k far candidates):
// verifies that idle/standing players do not walk every component list and re-read every far entity's position
// 10 times a second, while still looting fresh drops, corpses, fast travel, moving targets and smash props promptly.
using Kiln;
using Kiln.TestKit;
using System.Reflection;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class StandingStepCostTests(ITestOutputHelper output)
{
    private static readonly string[][] Lists =
        [[LootLoop.PickupComponent], [LootLoop.OfferComponent], [LootLoop.InventoryComponent], [LootLoop.LootMarkerComponent]];

    private static readonly Guid TSmash = new("00000000-0000-0000-0000-00000000b001");

    private static SmashTable SmashTableFixture() => SmashTable.Parse(new StringReader($"# test\n{TSmash}\tsmash\tA\n"));

    [Fact]
    public void Three_standing_players_in_big_world_keep_find_and_position_cost_low()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        var p2 = rig.Game.AddPlayer(x: 4);
        var p3 = rig.Game.AddPlayer(x: 12);
        rig.Loop.SetPersonal(p2, new PersonalSettings { OpenDelay = 0 });
        rig.Loop.SetPersonal(p3, new PersonalSettings { OpenDelay = 0 });

        for (var i = 0; i < 12_000; i++)
            rig.Game.Add(LoopRig.Unknown, 100 + (i * 7919L) % 4000, Lists[i % 4]);

        rig.Game.FindCostMicros = 500;
        rig.Game.PositionCostMicros = 1;

        // Warm up initial cold discovery.
        for (var i = 0; i < 120; i++) rig.StepAfter(16);

        var findsBefore = rig.Game.FindCalls.Values.Sum();
        var readsBefore = rig.Game.PositionReads;
        var microsBefore = rig.Game.Micros;

        // 10 seconds of standing still at 60 Hz (625 steps).
        const int steps = 625;
        for (var i = 0; i < steps; i++) rig.StepAfter(16);

        var finds = rig.Game.FindCalls.Values.Sum() - findsBefore;
        var reads = rig.Game.PositionReads - readsBefore;
        var micros = rig.Game.Micros - microsBefore;
        var avgPerStep = (double)micros / steps;

        output.WriteLine($"3 standing players, 12k far (10s): {finds} Find ({finds / 10.0:0.1}/s), " +
                         $"{reads} Position ({reads / 10.0:0}/s), {avgPerStep:0.0} us/step");

        Assert.True(finds <= 30, $"expected <= 30 Find calls over 10 s (got {finds})");
        Assert.True(reads <= 20_000, $"expected <= 20,000 Position reads over 10 s (got {reads})");
        Assert.True(avgPerStep <= 80.0, $"expected <= 80 us/step average (got {avgPerStep:0.1} us/step)");
    }

    [Fact]
    public void Standing_players_still_loot_fresh_drops_fast_travel_and_moving_targets_promptly()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        for (var i = 0; i < 4_000; i++)
            rig.Game.Add(LoopRig.Unknown, 100 + (i * 7919L) % 4000, Lists[i % 4]);
        var farTwig = rig.Game.Add(LoopRig.Twig, 3001, [], pickupItem: 1);
        var movingTwig = rig.Game.Add(LoopRig.Twig, 60, [], pickupItem: 1);
        rig.Game.FindCostMicros = 200;
        rig.Game.PositionCostMicros = 1;

        // Warm up standing for 2 s.
        for (var i = 0; i < 125; i++) rig.StepAfter(16);
        Assert.Empty(rig.Game.Loots);

        // 1) Fresh drop spawned right next to the standing player -> looted within <= 200 ms.
        var fresh = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1);
        var tookMs = 0;
        for (var i = 0; i < 20 && !rig.Game.Loots.Any(l => l.Host == fresh.Id); i++)
        {
            rig.StepAfter(16);
            tookMs += 16;
        }
        Assert.Contains(rig.Game.Loots, l => l.Host == fresh.Id);
        Assert.True(tookMs <= 200, $"fresh drop took {tookMs} ms");

        // 2) Far entity moves close (60 m -> 3 m) -> looted within <= 2500 ms.
        movingTwig.Position = new WorldPosition(3, 0, 0);
        tookMs = 0;
        for (var i = 0; i < 160 && !rig.Game.Loots.Any(l => l.Host == movingTwig.Id); i++)
        {
            rig.StepAfter(16);
            tookMs += 16;
        }
        Assert.Contains(rig.Game.Loots, l => l.Host == movingTwig.Id);
        Assert.True(tookMs <= 2500, $"moving target took {tookMs} ms");

        // 3) Player fast-travels to x = 3000 -> cached far twig looted within <= 200 ms.
        rig.Game.PlayerList[0] = rig.Game.PlayerList[0] with { Position = new WorldPosition(3000, 0, 0) };
        tookMs = 0;
        for (var i = 0; i < 20 && !rig.Game.Loots.Any(l => l.Host == farTwig.Id); i++)
        {
            rig.StepAfter(16);
            tookMs += 16;
        }
        Assert.Contains(rig.Game.Loots, l => l.Host == farTwig.Id);
        Assert.True(tookMs <= 200, $"fast-travel target took {tookMs} ms");
    }

    private sealed class StandingSmashWorld : ISmashWorld
    {
        public readonly Dictionary<EntityId, SmashTarget> Entities = new();
        public readonly List<EntityId> AllIds = [];
        public readonly List<EntityId> Hits = [];
        public long Micros, FindCostMicros = 500, PositionCostMicros = 1;
        public long CandidateCalls, PositionCalls;
        private uint _next = 100;

        public EntityId Add(Guid template, double x)
        {
            var e = new EntityId(_next++);
            Entities[e] = new SmashTarget(e, template, 1, new WorldPosition(x, 0, 0), e.Value);
            AllIds.Add(e);
            return e;
        }

        public IReadOnlyList<EntityId> Candidates()
        {
            CandidateCalls++;
            Micros += 2 * FindCostMicros;
            return AllIds;
        }

        public bool CountAvailable = true;
        public bool Mobile;
        public int EntityCount() => CountAvailable ? Entities.Count : -1;
        public bool MayMove(EntityId entity) => Mobile;

        public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius) => [];
        public SmashTarget? Inspect(EntityId entity) => Entities.TryGetValue(entity, out var t) ? t : null;
        public long SpawnStamp(EntityId entity) => Entities.TryGetValue(entity, out var t) ? t.Stamp : 0;

        public WorldPosition? PositionOf(EntityId entity)
        {
            PositionCalls++;
            Micros += PositionCostMicros;
            return Entities.TryGetValue(entity, out var t) ? t.Position : null;
        }

        public bool InSaveZone(EntityId player) => false;
        public bool NearBuildZone(EntityId player) => false;
        public void Hit(EntityId player, in SmashTarget target, SmashKind kind) => Hits.Add(target.Entity);
        public bool SightAvailable => false;
        public Sight LineOfSight(EntityId player, EntityId target, double toHeight) => Sight.Visible;
    }

    [Fact]
    public void Three_standing_players_in_smash_share_far_positions_and_keep_cost_low()
    {
        var world = new StandingSmashWorld();
        for (var i = 0; i < 10_000; i++) world.Add(TSmash, 100 + (i * 7919L) % 4000);
        var farBarrel = world.Add(TSmash, 5002);

        long now = 1_000;
        var smash = new global::KilnAutoLoot.Server.Smash(null!, world, () => now, SmashTableFixture, () => world.Micros);
        var settings = new PersonalSettings { Radius = 15f, Smash = true };
        var limits = new ServerLimits();

        var players = new (EntityId Id, WorldPosition Pos, long Next)[]
        {
            (new EntityId(1), new WorldPosition(0, 0, 0), 1_000),
            (new EntityId(2), new WorldPosition(4, 0, 0), 1_350),
            (new EntityId(3), new WorldPosition(12, 0, 0), 1_700),
        };

        void StepAll(int count)
        {
            for (var s = 0; s < count; s++)
            {
                now += 16;
                var first = smash.BeginStep(players.Length);
                for (var i = 0; i < players.Length; i++)
                {
                    var idx = (first + i) % players.Length;
                    var p = players[idx];
                    var due = now >= p.Next;
                    var pending = smash.Pending(p.Id);
                    if (!due && !pending) continue;
                    if (due)
                    {
                        players[idx].Next = now + 1000;
                        smash.Run(p.Id, p.Pos, settings, limits);
                    }
                    else smash.Resume(p.Id, p.Pos, settings, limits);
                }
            }
        }

        // Warm up 2 s so all initial cold positions are cached.
        StepAll(125);

        var candsBefore = world.CandidateCalls;
        var posBefore = world.PositionCalls;
        var microsBefore = world.Micros;

        // 10 s standing still (625 steps).
        StepAll(625);

        var cands = world.CandidateCalls - candsBefore;
        var pos = world.PositionCalls - posBefore;
        var avgPerStep = (double)(world.Micros - microsBefore) / 625;

        output.WriteLine($"3 standing players, 10k smash far (10s): {cands} Candidates, {pos} Position ({pos / 10.0:0}/s), {avgPerStep:0.1} us/step");

        Assert.True(cands <= 8, $"expected <= 8 smash Candidates refreshes over 10 s (got {cands})");
        Assert.True(pos <= 35_000, $"expected <= 35,000 smash Position calls over 10 s (got {pos})");
        Assert.True(avgPerStep <= 80.0, $"expected <= 80 us/step smash average (got {avgPerStep:0.1} us/step)");

        // Moving player 2 over to the cached far barrel smashes it on their next pass.
        players[1].Pos = new WorldPosition(5000, 0, 0);
        StepAll(80);
        Assert.Contains(farBarrel, world.Hits);
    }

    [Fact]
    public void Smash_BeginStep_honors_microseconds_already_spent_by_loot_loop()
    {
        var world = new StandingSmashWorld { FindCostMicros = 0, PositionCostMicros = 2 };
        for (var i = 0; i < 2000; i++) world.Add(TSmash, 200 + i);
        world.Add(TSmash, 2.0);
        long now = 1_000;
        var smash = new global::KilnAutoLoot.Server.Smash(null!, world, () => now, SmashTableFixture, () => world.Micros);
        var settings = new PersonalSettings { Radius = 15f, Smash = true };
        var limits = new ServerLimits();

        var m0 = world.Micros;
        smash.BeginStep(1, usedMicros: 3_000);
        smash.Run(new EntityId(1), new WorldPosition(0, 0, 0), settings, limits);
        var spent = world.Micros - m0;

        Assert.True(spent <= 1_100, $"expected Smash to use only the remaining ~1000 us (spent {spent} us)");
        Assert.True(smash.Pending(new EntityId(1)));
    }

    [Fact]
    public void A_full_budget_leaves_discovery_pending_without_running_another_Find()
    {
        var world = new StandingSmashWorld();
        var barrel = world.Add(TSmash, 2);
        var player = new EntityId(1);
        var smash = new global::KilnAutoLoot.Server.Smash(null!, world, () => 1000, SmashTableFixture, () => world.Micros);
        smash.BeginStep(1, LootLoop.StepBudgetMicros);
        smash.Run(player, default, new PersonalSettings { Smash = true }, new ServerLimits());
        Assert.True(smash.Pending(player));
        Assert.Equal(0, world.CandidateCalls);
        smash.BeginStep(1);
        smash.Resume(player, default, new PersonalSettings { Smash = true }, new ServerLimits());
        Assert.Contains(barrel, world.Hits);
    }

    [Fact]
    public void Long_discovery_can_finish_after_the_next_pass_is_due()
    {
        var world = new StandingSmashWorld { FindCostMicros = 2000 };
        var barrel = world.Add(TSmash, 2);
        var player = new EntityId(1);
        long now = 1000;
        var smash = new global::KilnAutoLoot.Server.Smash(null!, world, () => now, SmashTableFixture, () => world.Micros);
        smash.BeginStep(1);
        smash.Run(player, default, new PersonalSettings { Smash = true }, new ServerLimits());
        Assert.True(smash.Pending(player));
        now += 1001;
        smash.BeginStep(1);
        smash.Resume(player, default, new PersonalSettings { Smash = true }, new ServerLimits());
        Assert.Contains(barrel, world.Hits);
    }

    [Fact]
    public void Server_gives_smash_a_turn_while_loot_keeps_spending_the_whole_budget()
    {
        using var kiln = new KilnHarness();
        var player = kiln.Players.Join("Guest", position: new WorldPosition(0, 0, 0));
        kiln.Step(2);
        var rig = new LoopRig(s => s.Smash = true);
        Assert.Equal(rig.Player, player.Entity);
        for (var i = 0; i < 100; i++) rig.Game.Add(LoopRig.Unknown, 2000 + i, Lists[0]);
        rig.Game.FindCostMicros = rig.Game.PositionCostMicros = LootLoop.StepBudgetMicros;
        var world = new StandingSmashWorld { FindCostMicros = 2000, PositionCostMicros = 0 };
        var barrel = world.Add(TSmash, 2);
        var smash = new global::KilnAutoLoot.Server.Smash(rig.Data, world, () => rig.Clock.NowMs, SmashTableFixture, () => world.Micros);
        var server = new LootServer(rig.Data);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        void Set(string name, object value) => typeof(LootServer).GetField(name, flags)!.SetValue(server, value);
        Set("_config", Activator.CreateInstance(typeof(ModConfig<ServerSettings>), flags,
            binder: null, args: [null, "budget", ConfigKind.Server], culture: null)!);
        Set("_smash", smash);
        Set("_loop", rig.Loop);
        Set("_running", true);
        Set("_enabled", true);
        Set("_looting", true);
        var tick = typeof(LootServer).GetMethod("OnTick", flags)!.CreateDelegate<TickHandler>(server);
        var clock = (TickClock)typeof(LootServer).GetField("_clock", flags)!.GetValue(server)!;
        kiln.Run(() =>
        {
            for (var i = 0; i < 10; i++)
            {
                clock.Advance(16);
                rig.Clock.NowMs += 16;
                var before = rig.Game.Micros + world.Micros;
                tick(default);
                Assert.True(rig.Game.Micros + world.Micros - before <= LootLoop.StepBudgetMicros);
            }
        });
        Assert.True(rig.Game.PositionReads > 0);
        Assert.Contains(barrel, world.Hits);
    }

    [Fact]
    public void Slow_player_snapshot_cannot_pin_the_first_ready_target_forever()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        var twig = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1);
        rig.Game.PlayerCostMicros = LootLoop.StepBudgetMicros;
        for (var i = 0; i < 100 && rig.Game.Loots.Count == 0; i++) rig.StepAfter();
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Smash_checks_mobile_targets_or_an_unwatched_world_on_the_next_pass(bool mobile)
    {
        var world = new StandingSmashWorld { CountAvailable = mobile, Mobile = mobile };
        var barrel = world.Add(TSmash, 3000);
        long now = 1000;
        var smash = new global::KilnAutoLoot.Server.Smash(null!, world, () => now, SmashTableFixture, () => world.Micros);
        var player = new EntityId(1);
        smash.BeginStep(1);
        smash.Run(player, default, new PersonalSettings { Smash = true }, new ServerLimits());
        Assert.Empty(world.Hits);
        world.Entities[barrel] = world.Entities[barrel] with { Position = new WorldPosition(1, 0, 0) };
        now += 1000;
        smash.BeginStep(1);
        smash.Run(player, default, new PersonalSettings { Smash = true }, new ServerLimits());
        Assert.Contains(barrel, world.Hits);
    }

    [Fact]
    public void A_reported_replacement_discards_smash_retries_and_its_shared_snapshot_immediately()
    {
        var world = new StandingSmashWorld();
        var id = world.Add(TSmash, 1);
        long now = 1000;
        var smash = new global::KilnAutoLoot.Server.Smash(null!, world, () => now, SmashTableFixture, () => world.Micros);
        var player = new EntityId(1);
        var settings = new PersonalSettings { Smash = true };
        var limits = new ServerLimits();
        smash.BeginStep(1);
        smash.Run(player, default, settings, limits);
        Assert.Single(world.Hits);
        now += 100;
        smash.InvalidateEntity(id);
        smash.BeginStep(1);
        smash.Run(new EntityId(2), default, settings, limits);
        Assert.Equal(2, world.CandidateCalls);
        Assert.Equal([id, id], world.Hits);
    }
}
