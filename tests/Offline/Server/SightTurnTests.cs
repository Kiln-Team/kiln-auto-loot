// SPDX-License-Identifier: MIT
// "Only what I can see" with a 50 m radius and many pickups out of sight: whose line of sight is checked when the game
// lets in fewer rays than there are targets. It lets a ray in while a step has spent less than 500 us on them; on
// players' PCs one takes 60 us to 1.6 ms. Until 0.2.39 every scan began at the same nearest ones, whose last answer had
// run out by then, and a pickup in plain view behind enough of them was never looked at.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;
using Xunit;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class SightTurnTests(ITestOutputHelper output)
{
    private const double StepMs = 1000.0 / 60;

    private sealed class Ground
    {
        public readonly LoopRig Rig = new(s => { s.Radius = 50; s.VisibleOnly = true; s.OpenDelay = 0; s.Smash = false; });
        public readonly List<FakeEntity> Hidden = [];
        public readonly Dictionary<EntityId, (long At, long Most)> Looks = new();
        public readonly long Start;
        public long Rays, MostRays, Steps;
        private readonly int _raysPerStep;
        private double _ms;

        public Ground(int hidden, long rayMicros)
        {
            Rig.Game.SightCostMicros = rayMicros;
            _raysPerStep = (int)Math.Min(64, (500 + rayMicros - 1) / rayMicros);
            Start = Rig.Clock.NowMs;
            _ms = Start;
            // even over the ground: half of them within 33 m
            for (var i = 0; i < hidden; i++)
            {
                var e = Rig.Game.Add(LoopRig.Twig, Math.Sqrt(1 + (i + 0.5) / hidden * (47 * 47 - 1)), [], pickupItem: 1);
                e.Sight = Sight.Hidden;
                Hidden.Add(e);
            }
            Rig.Game.Looked = e =>
            {
                Rays++;
                var l = Looks.GetValueOrDefault(e, (Start, 0));
                Looks[e] = (Rig.Clock.NowMs, Math.Max(l.Item2, Rig.Clock.NowMs - l.Item1));
            };
        }

        public bool Taken(FakeEntity e) => Rig.Game.Loots.Any(l => l.Host == e.Id);

        public long Run(double seconds, Func<bool>? done = null)
        {
            var from = Rig.Clock.NowMs;
            while (Rig.Clock.NowMs - from < seconds * 1000 && done?.Invoke() != true)
            {
                _ms += StepMs;
                Rig.Clock.NowMs = (long)_ms;
                Rig.Game.RaysLeft = _raysPerStep;
                var before = Rays;
                Rig.Loop.Step();
                MostRays = Math.Max(MostRays, Rays - before);
                Steps++;
            }
            return Rig.Clock.NowMs - from;
        }
    }

    public static TheoryData<int, long> Places()
    {
        var d = new TheoryData<int, long>();
        foreach (var hidden in new[] { 20, 60, 160, 300 })
            foreach (var ray in new long[] { 10, 60, 125, 366, 600, 1_100 }) d.Add(hidden, ray);
        return d;
    }

    [Theory]
    [MemberData(nameof(Places))]
    public void A_new_pickup_in_view_is_taken_soon_however_many_hidden_ones_are_nearer(int hidden, long rayMicros)
    {
        var g = new Ground(hidden, rayMicros);
        g.Run(20);
        long worst = 0;
        for (var i = 0; i < 8; i++)
        {
            var fresh = g.Rig.Game.Add(LoopRig.Twig, i % 2 == 0 ? 33 : 46, [], pickupItem: 1);
            worst = Math.Max(worst, g.Run(20, () => g.Taken(fresh)));
            Assert.True(g.Taken(fresh), $"{hidden} hidden, {rayMicros} us a ray: not taken within 20 s");
            g.Rig.Game.Remove(fresh);
            g.Run(1.23);
        }
        output.WriteLine($"{hidden} hidden, {rayMicros} us a ray: a new one in view taken after at most {worst} ms");
        Assert.True(worst <= 3_000, $"{hidden} hidden, {rayMicros} us a ray: {worst} ms");
    }

    [Theory]
    [MemberData(nameof(Places))]
    public void A_pickup_that_comes_into_view_is_taken_near_ones_soon_and_far_ones_within_a_bounded_time(int hidden, long rayMicros)
    {
        var g = new Ground(hidden, rayMicros);
        var beside = g.Rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1);
        var far = g.Rig.Game.Add(LoopRig.Twig, 48, [], pickupItem: 1);
        beside.Sight = far.Sight = Sight.Hidden;
        g.Run(60);
        beside.Sight = Sight.Visible;
        var near = g.Run(60, () => g.Taken(beside));
        far.Sight = Sight.Visible;
        var distant = g.Run(120, () => g.Taken(far));
        g.Run(60);
        var most = g.Hidden.Max(e => g.Looks.TryGetValue(e.Id, out var l) ? Math.Max(l.Most, g.Rig.Clock.NowMs - l.At) : long.MaxValue);
        output.WriteLine($"{hidden} hidden, {rayMicros} us a ray: 2 m away taken {near} ms after it came into view, 48 m away {distant} ms; " +
                         $"longest without a look {most} ms; {g.Rays * 1000.0 / (g.Rig.Clock.NowMs - g.Start):0} rays a second, at most {g.MostRays} in a step");
        Assert.True(g.Taken(beside) && near <= 4_000, $"2 m away: {near} ms");
        Assert.True(g.Taken(far) && distant <= 30_000, $"48 m away: {distant} ms");
        Assert.True(most <= 30_000, $"longest without a look: {most} ms");
    }

    [Fact]
    public void A_visible_pickup_gets_a_turn_even_among_visible_empty_chests()
    {
        var g = new Ground(hidden: 0, rayMicros: 600);
        for (var i = 0; i < 45; i++)
            g.Rig.Game.Add(LoopRig.Chest, 1 + i * 0.01, [LootLoop.InventoryComponent]).Slots = [];
        var far = g.Rig.Game.Add(LoopRig.Twig, 48, [], pickupItem: 1);
        g.Run(30, () => g.Taken(far));
        Assert.True(g.Taken(far), $"still waiting after {g.Rays} rays");
    }

    [Theory]
    [InlineData(50)]
    [InlineData(100)]
    public void A_player_still_waiting_keeps_their_place_when_other_players_targets_keep_changing(int metres)
    {
        // The server clamps settings to 50 m. Exercise the scheduler alone at twice that distance too.
        var turns = new SightTurns();
        var far = new SightTurns.Want(1, 1, null, false, metres);
        for (uint scan = 0; scan < 200; scan++)
        {
            turns.Begin();
            turns.Step(scan * 200);
            // One answer available. Entries for moving players can be gone before their next scan.
            var answered = false;
            for (uint i = 0; i < 64; i++)
            {
                var near = new SightTurns.Want(2 + i % 8, scan * 64 + i, null, false, 1);
                if (!turns.May(near, out _)) continue;
                if (answered) turns.Refused(near, stepSpent: true);
                else { turns.Answered(near); answered = true; }
            }
            if (!turns.May(far, out _)) continue;
            if (!answered) return;
            turns.Refused(far, stepSpent: true);
        }
        Assert.Fail("A changing list used up the waiting history of a stationary player.");
    }

    [Fact]
    public void Scheduling_a_changing_list_does_not_allocate_per_target_once_warm()
    {
        var turns = new SightTurns();
        void Scan(uint n)
        {
            turns.Begin();
            turns.Step(n * 100);
            for (uint i = 0; i < 512; i++)
            {
                var w = new SightTurns.Want(i % 8, n * 512 + i, null, false, i % 50);
                if (turns.May(w, out _)) turns.Refused(w, stepSpent: true);
            }
        }
        for (uint i = 0; i < 16; i++) Scan(i);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (uint i = 16; i < 80; i++) Scan(i);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void A_visible_pickup_behind_ten_hidden_ones_with_one_ray_a_step_is_taken()
    {
        // 0.2.39's shorter scans asked the first of the ten again each time its answer had run out; 0.2.38 needed two
        // steps a scan here, the second of which began at the eleventh
        var rig = new LoopRig(s => { s.Radius = 15; s.VisibleOnly = true; s.OpenDelay = 0; s.GroundLoot = false; });
        rig.Game.FindCostMicros = 895;
        rig.Game.PositionCostMicros = 20;
        for (var i = 1; i <= 10; i++) rig.Game.Add(LoopRig.Twig, i * 0.1, [], pickupItem: 1).Sight = Sight.Hidden;
        var seen = rig.Game.Add(LoopRig.Twig, 2, [], pickupItem: 1);
        void Steps(int count) { for (var i = 0; i < count; i++) { rig.Game.RaysLeft = 1; rig.StepAfter(20); } }
        Steps(100);
        rig.Loop.SetPersonal(rig.Player, new PersonalSettings { Radius = 15, VisibleOnly = true, OpenDelay = 0 });
        Steps(6_000);
        Assert.Contains(rig.Game.Loots, l => l.Host == seen.Id);
    }

    [Fact]
    public void With_enough_rays_each_hidden_pickup_is_asked_once_a_second_as_before()
    {
        var g = new Ground(hidden: 40, rayMicros: 10);
        g.Run(20);
        output.WriteLine($"{g.Rays} rays in 20 s");
        Assert.InRange(g.Rays, 40 * 17, 40 * 21);
        Assert.All(g.Hidden, e => Assert.InRange(g.Looks[e.Id].Most, 0, 1_250));
    }

    [Fact]
    public void A_chest_keeps_its_opening_delay_while_it_waits_longer_than_a_visit_for_another_ray()
    {
        var rig = new LoopRig(s => { s.OpenDelay = 1; s.VisibleOnly = true; });
        var chest = rig.Game.Add(LoopRig.Chest, 2, LoopRig.OfferInv);
        chest.Offer = new Offer(true, false, 7);
        chest.Slots = [new ContainerSlot(1, 6, 2)];
        rig.StepAfter(100);
        Assert.Equal(1, rig.Game.ActualSightRays);
        for (var i = 0; i < 150; i++)
        {
            rig.Game.RaysLeft = 0;
            rig.StepAfter(100);
        }
        Assert.Empty(rig.Game.Interacts); // no permission to open blind
        rig.Game.RaysLeft = 1;
        rig.StepAfter(100);
        Assert.Equal(2, rig.Game.ActualSightRays);
        Assert.Equal(chest.Id, Assert.Single(rig.Game.Interacts).Host);
    }

    [Fact]
    public void A_chest_in_view_opens_after_its_delay_while_hidden_things_want_every_ray()
    {
        var g = new Ground(hidden: 160, rayMicros: 600);
        g.Rig.Loop.SetPersonal(g.Rig.Player, new PersonalSettings { Radius = 50, VisibleOnly = true, OpenDelay = 1, Smash = false });
        g.Run(20);
        var chest = g.Rig.Game.Add(LoopRig.Chest, 20, LoopRig.OfferInv);
        chest.Offer = new Offer(true, false, 7);
        chest.Slots = [new ContainerSlot(1, 6, 2)];
        var took = g.Run(20, () => g.Rig.Game.Interacts.Any(i => i.Host == chest.Id));
        output.WriteLine($"chest opened after {took} ms");
        Assert.True(took <= 4_000, $"{took} ms");
    }
}
