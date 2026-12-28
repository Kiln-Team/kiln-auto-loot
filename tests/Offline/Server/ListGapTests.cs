// SPDX-License-Identifier: MIT
// What 0.2.39's kept lists must not lose (0.2.40): an entity that was off a list and comes back, or that gets its
// components, its template or its place a moment after its id.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Smasher = KilnAutoLoot.Server.Smash;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class ListGapTests
{
    // ---------------------------------------------------------------- looting

    private static LoopRig Rig(float openDelay = 0)
    {
        var rig = new LoopRig(s => { s.OpenDelay = openDelay; s.Radius = 50; });
        rig.Game.PickupItemFromTemplate = true;
        for (var i = 0; i < 20; i++) rig.Game.Add(LoopRig.Unknown, 200 + i, LoopRig.OfferInv);
        return rig;
    }

    /// <summary>Scans every 100 ms until <paramref name="done"/>; the ms it took, or -1.</summary>
    private static long Until(LoopRig rig, Func<bool> done, long limit)
    {
        for (long t = 0; t <= limit; t += 100)
        {
            if (done()) return t;
            rig.ScanAfter(100);
        }
        return -1;
    }

    private static void BecomesTwig(FakeEntity e)
    {
        e.Template = LoopRig.Twig;
        e.PickupItem = 0;
        e.Components.Add(LootLoop.PickupComponent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_replacement_on_a_new_list_cannot_use_the_previous_targets_clear_sight(bool absentForOneScan)
    {
        var rig = Rig();
        var chest = rig.Game.Add(LoopRig.Chest, 2, [LootLoop.InventoryComponent]);
        chest.Slots = [];
        chest.SpawnStamp = 0;
        chest.Serial = 0;
        rig.Loop.Scan();
        Assert.Equal(1, rig.Game.ActualSightRays);
        if (absentForOneScan)
        {
            rig.Game.Remove(chest);
            rig.ScanAfter(100);
        }
        var twig = rig.Game.Reuse(chest.Id, LoopRig.Twig, 2, [], pickupItem: 1);
        twig.SpawnStamp = 0;
        twig.Serial = 0;
        twig.Sight = Sight.Hidden;
        rig.Loop.NotifyWorldChanged(); // the lists refresh, but this id got no join
        rig.ScanAfter(100);
        Assert.Empty(rig.Game.Loots);
        Assert.Equal(2, rig.Game.ActualSightRays);
    }

    [Fact]
    public void What_is_new_on_a_list_is_looked_up_again()
    {
        var rig = Rig();
        var e = rig.Game.Add(LoopRig.Unknown, 2, [LootLoop.InventoryComponent]);   // stays on this list all the time
        rig.ScanFor(5_000);
        BecomesTwig(e);
        var took = Until(rig, () => rig.Game.Loots.Any(l => l.Host == e.Id), 20_000);
        Assert.InRange(took, 0, 2_300);   // the next list, at most 2 s away
    }

    [Fact]
    public void A_gap_too_short_for_any_list_does_not_leave_a_pickup_lying_for_good()
    {
        var rig = Rig();
        rig.ScanFor(5_000);
        var e = rig.Game.Add(LoopRig.Unknown, 2, [LootLoop.PickupComponent]);
        rig.ScanAfter(100);
        e.Components.Clear();
        rig.ScanAfter(100);
        BecomesTwig(e);
        var took = Until(rig, () => rig.Game.Loots.Any(l => l.Host == e.Id), 60_000);
        Assert.InRange(took, 0, LootLoop.UnknownAgainMs + LootLoop.UnknownSpreadMs + 100);
    }

    [Fact]
    public void Things_the_mod_does_not_know_are_not_looked_up_again_all_the_time()
    {
        var rig = Rig();
        for (var i = 0; i < 200; i++) rig.Game.Add(LoopRig.Unknown, 1 + i * 0.2, LoopRig.OfferInv);
        rig.ScanFor(2_000);
        var before = rig.Game.InspectCalls;
        rig.ScanFor(60_000);
        Assert.InRange(rig.Game.InspectCalls - before, 200 * 3, 200 * 6);   // each one every 10 to 15 s
    }

    [Fact]
    public void A_reported_harvest_target_is_harvested_again_after_a_short_absence()
    {
        var rig = Rig();
        var bush = rig.Game.Add(LoopRig.Bush, 2, [LootLoop.InventoryComponent]);
        rig.Loop.Scan();
        Assert.Single(rig.Game.Loots);
        bush.Components.Clear();
        rig.ScanFor(10_000);
        bush.Components.Add(LootLoop.InventoryComponent);
        rig.Loop.NotifyEntityChanged(bush.Id);
        rig.ScanFor(300);
        Assert.Equal(2, rig.Game.Loots.Count);
    }

    [Fact]
    public void Joins_reported_again_and_again_do_not_hold_a_chest_shut()
    {
        var rig = Rig(openDelay: 1);
        var chest = rig.Game.Add(LoopRig.Chest, 2, [LootLoop.InventoryComponent]);
        chest.Slots = [new ContainerSlot(0, 1, 3)];
        rig.Loop.Scan();
        for (var i = 0; i < 6 && rig.Game.Moves.Count == 0 && rig.Game.Loots.Count == 0; i++)
        {
            rig.ScanFor(900);
            rig.Loop.NotifyEntityChanged(chest.Id);
        }
        Assert.True(rig.Game.Moves.Count + rig.Game.Loots.Count > 0);
    }

    [Fact]
    public void A_pickup_whose_component_comes_a_moment_after_the_join_is_taken_at_once()
    {
        var rig = Rig();
        var e = rig.Game.Add(LoopRig.Twig, 2, []);
        rig.ScanFor(5_000);
        rig.Loop.NotifyEntityChanged(e.Id);
        rig.ScanAfter(100);
        BecomesTwig(e);
        var took = Until(rig, () => rig.Game.Loots.Any(l => l.Host == e.Id), 20_000);
        Assert.InRange(took, 0, 500);
    }

    [Fact]
    public void A_burst_of_joins_costs_one_more_list_not_one_a_scan()
    {
        var rig = Rig();
        rig.ScanFor(5_000);
        var before = rig.Game.FindCalls[LootLoop.InventoryComponent];
        for (var i = 0; i < 10; i++) rig.Loop.NotifyEntityChanged(new EntityId(50_000u + (uint)i));
        rig.ScanFor(1_500);
        Assert.InRange(rig.Game.FindCalls[LootLoop.InventoryComponent] - before, 2, 3);
    }

    [Fact]
    public void A_new_pickup_first_read_far_away_is_taken_soon_after_it_is_in_its_place()
    {
        var rig = Rig();
        rig.ScanFor(5_000);
        var all = new List<FakeEntity>();
        for (var i = 0; i < 24; i++)
        {
            var e = rig.Game.Add(LoopRig.Twig, 3_000, [], pickupItem: 0);
            rig.Loop.NotifyEntityChanged(e.Id);
            all.Add(e);
        }
        rig.ScanFor(300);
        foreach (var e in all) e.Position = new WorldPosition(2, 0, 0);
        var took = Until(rig, () => all.All(e => rig.Game.Loots.Any(l => l.Host == e.Id)), 20_000);
        Assert.InRange(took, 0, 2_500);
    }

    // ---------------------------------------------------------------- smashing

    private static readonly Guid Stone = new("22222222-0000-0000-0000-000000000002");
    private static readonly Guid Nothing = new("22222222-0000-0000-0000-0000000000ff");

    private sealed class Prop
    {
        public Guid Template = Stone;
        public WorldPosition At = new(2, 0, 0);
        public bool Listed = true;
    }

    private sealed class ListWorld : ISmashWorld
    {
        public readonly Dictionary<EntityId, Prop> Props = new();
        public readonly List<EntityId> Hits = [];
        public int Count = 1_000, Lists, Looked;
        public IReadOnlyList<EntityId> Candidates()
        {
            Lists++;
            return Props.Where(p => p.Value.Listed).Select(p => p.Key).ToList();
        }
        public int EntityCount() => Count;
        public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius) => [];
        public SmashTarget? Inspect(EntityId e)
        {
            Looked++;
            return Props.TryGetValue(e, out var p) ? new SmashTarget(e, p.Template, 1, p.At, e.Value) : null;
        }
        public long SpawnStamp(EntityId e) => e.Value;
        public WorldPosition? PositionOf(EntityId e) => Props.TryGetValue(e, out var p) ? p.At : null;
        public bool InSaveZone(EntityId player) => false;
        public bool NearBuildZone(EntityId player) => false;
        public void Hit(EntityId player, in SmashTarget target, SmashKind kind) { Hits.Add(target.Entity); Props.Remove(target.Entity); }
        public bool SightAvailable => false;
        public Sight LineOfSight(EntityId player, EntityId target, double toHeight) => Sight.Visible;
    }

    private long _now = 1_000_000;
    private readonly ListWorld _world = new();
    private readonly Smasher _smash;
    private static readonly EntityId A = new(1), B = new(2);

    public ListGapTests() => _smash = new Smasher(null!, _world, () => _now, () => SmashTable.Parse(new StringReader($"{Stone}\tstone\tB\n")), () => 0);

    private EntityId Add(uint id, Guid? template = null, double x = 2, bool listed = true)
    {
        _world.Props[new EntityId(0x8000_0000u + id)] = new Prop { Template = template ?? Stone, At = new WorldPosition(x, 0, 0), Listed = listed };
        return new EntityId(0x8000_0000u + id);
    }

    private void Pass(EntityId player, double x = 0)
    {
        _smash.BeginStep(1);
        _smash.Run(player, new WorldPosition(x, 0, 0), new PersonalSettings { Radius = 50, VisibleOnly = false }, new ServerLimits(), null);
    }

    /// <summary>One pass a second until the target is hit; the ms it took, or -1.</summary>
    private long HitAfter(EntityId target, long limit)
    {
        for (long t = 1_000; t <= limit; t += 1_000)
        {
            _now += 1_000;
            Pass(A);
            if (_world.Hits.Contains(target)) return t;
        }
        return -1;
    }

    [Fact]
    public void A_prop_that_left_the_list_and_came_back_as_a_stone_is_hit()
    {
        var e = Add(1, Nothing);
        Pass(A);                                   // the list at 0
        _now += 1_000; Pass(A);
        _now += 1_000; Pass(A);                    // seen last at 2 s
        _world.Props[e].Listed = false;
        _world.Count++;
        _now += 1_000; Pass(A);                    // the list at 3 s is without it
        _world.Props[e].Listed = true;
        _world.Props[e].Template = Stone;
        _world.Count++;
        Assert.Equal(1_000, HitAfter(e, 60_000));
    }

    [Fact]
    public void A_gap_between_two_lists_does_not_leave_a_stone_standing_for_good()
    {
        var e = Add(1, Nothing);
        Pass(A);
        _world.Props[e].Listed = false;
        _now += 1_000; Pass(A);
        _now += 1_000; Pass(A);
        _world.Props[e].Listed = true;
        _world.Props[e].Template = Stone;
        Assert.InRange(HitAfter(e, 60_000), 0, Smasher.UnknownAgainMs + Smasher.UnknownSpreadMs + 1_000);
    }

    [Fact]
    public void A_prop_that_left_the_list_far_away_and_came_back_beside_the_player_is_read_at_once()
    {
        var e = Add(1, x: 1_000);
        Pass(A);
        for (var i = 0; i < 16; i++) { _now += 1_000; Pass(A); }   // read far away more than once: its next read is 15 s off
        _world.Props[e].Listed = false;
        _world.Count++;
        _now += 1_000; Pass(A);
        _world.Props[e].Listed = true;
        _world.Props[e].At = new WorldPosition(2, 0, 0);
        _world.Count++;
        Assert.Equal(1_000, HitAfter(e, 60_000));
    }

    [Fact]
    public void New_stones_first_read_far_away_are_hit_soon_after_they_are_in_their_place()
    {
        Pass(A);
        var all = Enumerable.Range(1, 8).Select(i => Add((uint)i * 7, x: 3_000)).ToList();
        foreach (var e in all) _smash.InvalidateEntity(e);
        _now += 1_000; Pass(A);
        foreach (var e in all) _world.Props[e].At = new WorldPosition(2, 0, 0);
        for (var i = 0; i < 5; i++) { _now += 1_000; Pass(A); }   // read again within 2 s, four hits a second
        Assert.Equal(8, _world.Hits.Count);
    }

    [Fact]
    public void A_stone_whose_component_comes_a_moment_after_the_join_is_hit_in_the_next_pass()
    {
        Pass(A);
        _now += 1_000; Pass(A);
        _now += 900;
        var e = Add(1, listed: false);
        _smash.InvalidateEntity(e);
        _now += 100; Pass(A);
        _world.Props[e].Listed = true;
        Assert.Equal(1_000, HitAfter(e, 60_000));
    }

    [Fact]
    public void A_player_who_moved_gets_a_new_list_also_when_another_player_just_had_one()
    {
        Pass(A);
        _now += 100; Pass(B);
        _now += 3_000; Pass(A);          // the list everybody shares
        _now += 100; Pass(B, x: 30);     // moved: this list is 100 ms old and is shared
        var e = Add(1, x: 30);           // near the place where the second player stands now; nobody reports it
        _now += 900; Pass(A);
        _now += 100;
        Pass(B, x: 30);
        Assert.Contains(e, _world.Hits);
    }

    [Fact]
    public void Props_the_mod_does_not_know_are_not_looked_up_again_all_the_time()
    {
        for (uint i = 1; i <= 100; i++) Add(i, Nothing, x: 1 + i * 0.3);
        Pass(A);
        var before = _world.Looked;
        for (var i = 0; i < 60; i++) { _now += 1_000; Pass(A); }
        Assert.InRange(_world.Looked - before, 100 * 3, 100 * 6);
    }
}
