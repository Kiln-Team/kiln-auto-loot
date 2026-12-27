// SPDX-License-Identifier: MIT
using System.Collections;
using System.Reflection;
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class DiscoveryReviewTests
{
    private static LoopRig Far()
    {
        var rig = new LoopRig(s => { s.OpenDelay = 0; s.Radius = 1; });
        rig.Game.PickupItemFromTemplate = true;
        // Put the interesting entity beyond the first fast-path slice and outside the near margin.
        for (var i = 0; i < 512; i++) rig.Game.Add(LoopRig.Unknown, 2000 + i, [LootLoop.PickupComponent]);
        return rig;
    }

    [Fact]
    public void Radius_increase_covers_far_slice_tail_in_the_first_scan()
    {
        var rig = Far();
        var twig = rig.Game.Add(LoopRig.Twig, 41, [], pickupItem: 0);
        rig.Loop.Scan();
        rig.Loop.SetPersonal(rig.Player, new PersonalSettings { Radius = 50, OpenDelay = 0 });
        rig.ScanAfter(100);
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
    }

    [Theory]
    [InlineData("drop")]
    [InlineData("Actor")]
    [InlineData("ServerSlotAttachment")]
    [InlineData("Velocity")]
    [InlineData("missing")]
    public void A_far_mobile_or_temporarily_unreadable_target_is_checked_live(string kind)
    {
        var rig = Far();
        var twig = rig.Game.Add(LoopRig.Twig, 3001, [LootLoop.PickupComponent, kind], pickupItem: kind == "drop" ? 1u : 0u);
        twig.MissingPosition = kind == "missing";
        rig.Loop.Scan();
        twig.Position = new WorldPosition(0.5, 0, 0);
        twig.MissingPosition = false;
        rig.ScanAfter(100);
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
    }

    [Fact]
    public void No_reliable_entity_count_means_live_positions_even_for_an_id_reused_with_no_stamp()
    {
        var rig = Far();
        rig.Game.CountAvailable = false;
        var old = rig.Game.Add(LoopRig.Unknown, 3001, [LootLoop.PickupComponent]);
        old.SpawnStamp = 0;
        rig.Loop.Scan();
        rig.Game.Reuse(old.Id, LoopRig.Twig, 0.5, [], pickupItem: 1).SpawnStamp = 0;
        rig.ScanAfter(100);
        Assert.Contains(rig.Game.Loots, l => l.Host == old.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_same_count_replacement_during_a_pause_is_seen_on_the_first_scan_back(bool offline)
    {
        var rig = Far();
        var player = rig.Game.PlayerList[0];
        rig.Loop.Scan();
        var old = rig.Game.Entities.Values.First();
        rig.Game.Remove(old);
        var twig = rig.Game.Add(LoopRig.Twig, 0.5, [], pickupItem: 1);
        rig.Loop.NotifyEntityChanged(twig.Id);
        if (offline) rig.Game.PlayerList.Clear();
        else rig.Loop.SetWindowOpen(rig.Player, true);
        rig.ScanAfter(100);
        if (offline) rig.Game.PlayerList.Add(player);
        else rig.Loop.SetWindowOpen(rig.Player, false);
        rig.ScanAfter(100);
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
    }

    [Fact]
    public void An_explicit_replacement_also_discards_the_zero_stamp_template()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        var old = rig.Game.Add(LoopRig.Unknown, 1, [LootLoop.PickupComponent]);
        old.SpawnStamp = 0;
        rig.Loop.Scan();
        Assert.NotNull(rig.Loop.Cached(old.Id));
        rig.Game.Reuse(old.Id, LoopRig.Twig, 1, [], pickupItem: 1).SpawnStamp = 0;
        rig.Loop.NotifyEntityChanged(old.Id);
        Assert.Null(rig.Loop.Cached(old.Id));
        rig.ScanAfter(100);
        Assert.Contains(rig.Game.Loots, l => l.Host == old.Id);
    }

    [Fact]
    public void A_second_pickup_under_the_same_id_does_not_inherit_the_first_take_delay()
    {
        var rig = new LoopRig(s => s.OpenDelay = 0);
        var first = rig.Game.Add(LoopRig.Twig, 1, [], pickupItem: 1);
        first.SpawnStamp = 0;
        first.Serial = 0;
        rig.Loop.Scan();
        Assert.Single(rig.Game.Loots);
        var next = rig.Game.Reuse(first.Id, LoopRig.Twig, 1, [], pickupItem: 1);
        next.SpawnStamp = 0;
        next.Serial = 0;
        rig.Loop.NotifyEntityChanged(first.Id);
        rig.ScanAfter(100);
        Assert.Equal(2, rig.Game.Loots.Count);
    }

    [Fact]
    public void A_player_who_left_during_a_sliced_snapshot_does_not_reappear_as_a_default_player()
    {
        var rig = new LoopRig();
        var second = rig.Game.AddPlayer(x: 400);
        rig.Loop.SetPersonal(second, new PersonalSettings());
        rig.Game.PlayerCostMicros = LootLoop.StepBudgetMicros;
        rig.StepAfter();
        rig.Loop.Leave(second);
        rig.Game.PlayerList.RemoveAt(1);
        for (var i = 0; i < 20; i++) rig.StepAfter();
        Assert.DoesNotContain(second, rig.Loop.Players.Keys);
    }

    [Fact]
    public void Runtime_bags_without_movement_components_are_live_in_both_real_adapters()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Step(2);
        kiln.Run(() =>
        {
            var id = new EntityId(345);
            Assert.True(new KilnGame(_ => { }).MayMove(id));
            Assert.True(new KilnSmashWorld().MayMove(id));
        });
    }

    [Fact]
    public void Two_players_cross_the_margin_and_one_wakes_up_in_a_distant_cell()
    {
        var rig = Far();
        var other = rig.Game.AddPlayer(x: 1000);
        rig.Loop.SetPersonal(other, new PersonalSettings { Radius = 1, OpenDelay = 0 });
        var edge = rig.Game.Add(LoopRig.Twig, 17, [], pickupItem: 0);
        var second = rig.Game.Add(LoopRig.Twig, 1001, [], pickupItem: 0);
        var distant = rig.Game.Add(LoopRig.Twig, 4000, [], pickupItem: 0);
        rig.Loop.Scan();
        Assert.Contains(rig.Game.Loots, l => l.Guest == other && l.Host == second.Id);
        Assert.DoesNotContain(rig.Game.Loots, l => l.Host == edge.Id || l.Host == distant.Id);
        var guest = rig.Game.PlayerList[1];
        rig.Game.PlayerList.RemoveAt(1);   // dead players do not appear in Players()
        for (var step = 1; step <= 16; step++)
        {
            rig.Game.PlayerList[0] = rig.Game.PlayerList[0] with { Position = new WorldPosition(step, 0, 0) };
            rig.ScanAfter(100);
        }
        Assert.Contains(rig.Game.Loots, l => l.Guest == rig.Player && l.Host == edge.Id);
        rig.Game.PlayerList.Add(guest with { Position = new WorldPosition(4000, 0, 0) });
        rig.ScanAfter(100);
        Assert.Contains(rig.Game.Loots, l => l.Guest == other && l.Host == distant.Id);
    }

    [Fact]
    public void The_server_signal_replaces_an_id_inside_a_warm_far_partition()
    {
        var rig = Far();
        var server = new LootServer(rig.Data);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(LootServer).GetField("_loop", flags)!.SetValue(server, rig.Loop);
        var change = typeof(LootServer).GetMethod("EntityChanged", flags)!.CreateDelegate<Action<EntityId>>(server);
        var old = rig.Game.Add(LoopRig.Unknown, 3020, [LootLoop.PickupComponent]);
        rig.Loop.Scan();
        var twig = rig.Game.Reuse(old.Id, LoopRig.Twig, 0.5, [], pickupItem: 0);
        change(twig.Id);
        rig.ScanAfter(100);
        Assert.Contains(rig.Game.Loots, l => l.Host == twig.Id);
    }

    [Fact]
    public void Repeated_cell_churn_reclaims_old_positions_and_reset_drops_the_last_batch()
    {
        var game = new FakeGame();
        var clock = new FakeClock { NowMs = 1_000_000 };
        var index = new CandidateIndex(game, clock, () => game.Micros);
        var positions = (IDictionary)typeof(CandidateIndex).GetField("_positions",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(index)!;
        for (var batch = 0; batch < 240; batch++)
        {
            game.Entities.Clear();
            for (var i = 0; i < 128; i++) game.Add(LoopRig.Unknown, 100 + i, [LootLoop.OfferComponent]);
            clock.NowMs += 30_000;
            index.Begin([(default, 15)]);
            Assert.True(index.StartPrepare(LootLoop.OfferComponent));
            while (index.StepPrepare()) { }
            Assert.Equal(128, positions.Count);
        }
        index.Reset();
        Assert.Empty(positions);
    }
}
