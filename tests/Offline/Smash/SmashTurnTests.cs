// SPDX-License-Identifier: MIT
// Who is looked at when, in a place with some hundred props out of sight inside a 50 m radius: the prop beside the player
// soon, every other one within a bounded time, on fast PCs and on ones where a single line-of-sight ray takes longer
// than the 500 us the game gives all rays of a step. Drives the server's own step (LootServer.OnTick), because the rule
// that starts a pass is part of what is tested: before 0.2.40 the tests had one of their own.
using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnAutoLoot.Core;
using KilnAutoLoot.Offline.LootServerTests;
using KilnAutoLoot.Server;
using Xunit;
using Smasher = KilnAutoLoot.Server.Smash;

namespace KilnAutoLoot.Offline.Smash;

public sealed class SmashTurnTests(ITestOutputHelper output)
{
    private static readonly Guid TProp = new("00000000-0000-0000-0000-00000000b001");
    private const double StepMs = 1000.0 / 60;

    private static SmashTable Table() => SmashTable.Parse(new StringReader($"# test\n{TProp}\tsmash\tA\n"));

    private sealed class Prop
    {
        public required EntityId Id;
        public required WorldPosition At;
        public bool Seen;
        public int Body, Above;        // rays the game answered
        // per player: the last look that has both answers (or a clear one), and the longest time between two such looks
        public readonly Dictionary<uint, (long At, long Most)> Looks = new();

        public long MostBetween(EntityId player, long from, long now) =>
            Looks.TryGetValue(player.Value, out var l) ? Math.Max(l.Most, now - l.At) : now - from;
    }

    /// <summary>The game's own rule for rays (native/services/queries/budget.h): a ray is let in while fewer than 64 were
    /// cast and less than 500 us were spent in the step, however long it then takes.</summary>
    private sealed class Place : ISmashWorld
    {
        public readonly Dictionary<EntityId, Prop> Props = new();
        public readonly Dictionary<EntityId, long> Hits = new();
        public const long Start = 1_000_000;
        public long Now, Micros, RayMicros;
        public int OthersMicros;       // what other mods' rays and the loot loop spend first in each step
        public bool NoRays;            // the game refuses every one
        public long StepRayMicros, MostStepMicros;
        public int StepRays, MostStepRays;
        private long _stepAt;
        private uint _next = 0x8000_0100;

        public Prop Add(double x, double z = 0, bool seen = false)
        {
            var p = new Prop { Id = new EntityId(_next++), At = new WorldPosition(x, 0, z), Seen = seen };
            Props[p.Id] = p;
            return p;
        }

        public void NewStep()
        {
            StepRays = 0;
            StepRayMicros = 0;
            _stepAt = Micros;
        }

        public void EndStep() => MostStepMicros = Math.Max(MostStepMicros, Micros - _stepAt);

        public IReadOnlyList<EntityId> Candidates() => Props.Keys.ToList();
        public int EntityCount() => Props.Count;
        public IReadOnlyList<EntityId> Within(IReadOnlyList<EntityId> candidates, WorldPosition at, double radius) => [];
        public SmashTarget? Inspect(EntityId entity)
        {
            Micros += 6;
            return Props.TryGetValue(entity, out var p) ? new SmashTarget(entity, TProp, 1, p.At, entity.Value) : null;
        }
        public long SpawnStamp(EntityId entity) => entity.Value;
        public WorldPosition? PositionOf(EntityId entity)
        {
            Micros++;
            return Props.TryGetValue(entity, out var p) ? p.At : null;
        }
        public bool InSaveZone(EntityId player) => false;
        public bool NearBuildZone(EntityId player) => false;
        public void Hit(EntityId player, in SmashTarget target, SmashKind kind)
        {
            Hits[target.Entity] = Now;
            Props.Remove(target.Entity);
        }
        public bool SightAvailable => true;

        public Sight LineOfSight(EntityId player, EntityId target, double toHeight)
        {
            if (NoRays || StepRays >= 64 || StepRayMicros + OthersMicros >= 500) return Sight.Later;
            StepRays++;
            MostStepRays = Math.Max(MostStepRays, StepRays);
            StepRayMicros += RayMicros;
            Micros += RayMicros;
            var p = Props[target];
            var above = toHeight == Smasher.AboveSightHeight;
            if (above) p.Above++; else p.Body++;
            if (p.Seen || above)
            {
                var l = p.Looks.GetValueOrDefault(player.Value, (Start, 0));
                p.Looks[player.Value] = (Now, Math.Max(l.Item2, Now - l.Item1));
            }
            return p.Seen ? Sight.Visible : Sight.Hidden;
        }
    }

    private sealed class Hosted : IDisposable
    {
        private readonly KilnHarness _kiln = new();
        private readonly TickHandler _tick;
        private readonly TickClock _clock;
        private readonly LoopRig _rig;
        private double _ms;
        public readonly Place Place;
        public long Now => Place.Now;
        public readonly EntityId Player, Second;

        public Hosted(long rayMicros, bool twoPlayers = false)
        {
            Place = new Place { RayMicros = rayMicros };
            Player = _kiln.Players.Join("Guest", position: new WorldPosition(0, 0, 0)).Entity;
            if (twoPlayers) Second = _kiln.Players.Join("Friend", position: new WorldPosition(1, 0, 0)).Entity;
            _kiln.Step(2);
            void Wide(PersonalSettings s) { s.Smash = true; s.Radius = 50; s.VisibleOnly = true; }
            _rig = new LoopRig(Wide);
            Assert.Equal(_rig.Player, Player);
            if (twoPlayers)
            {
                Assert.Equal(_rig.Game.AddPlayer(x: 1), Second);
                var s = new PersonalSettings();
                Wide(s);
                _rig.Loop.SetPersonal(Second, s);
            }
            var smash = new Smasher(_rig.Data, Place, () => Place.Now, Table, () => Place.Micros);
            var server = new LootServer(_rig.Data);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            void Set(string name, object value) => typeof(LootServer).GetField(name, flags)!.SetValue(server, value);
            Set("_config", Activator.CreateInstance(typeof(ModConfig<ServerSettings>), flags, binder: null,
                args: [null, "turns", ConfigKind.Server], culture: null)!);
            Set("_smash", smash);
            Set("_loop", _rig.Loop);
            Set("_running", true);
            Set("_enabled", true);
            Set("_looting", true);
            _tick = typeof(LootServer).GetMethod("OnTick", flags)!.CreateDelegate<TickHandler>(server);
            _clock = (TickClock)typeof(LootServer).GetField("_clock", flags)!.GetValue(server)!;
            Place.Now = Place.Start;
            _ms = Place.Now;
        }

        /// <summary>Server steps at 60 a second for this long, or until <paramref name="done"/>; the time that passed.</summary>
        public long Run(double seconds, Func<bool>? done = null)
        {
            var from = Now;
            _kiln.Run(() =>
            {
                while (Now - from < seconds * 1000 && done?.Invoke() != true)
                {
                    var before = Now;
                    _ms += StepMs;
                    Place.Now = (long)_ms;
                    _clock.Advance(Now - before);
                    _rig.Clock.NowMs += Now - before;
                    Place.NewStep();
                    _tick(default);
                    Place.EndStep();
                }
            });
            return Now - from;
        }

        public void Dispose() => _kiln.Dispose();
    }

    /// <summary>Props out of sight, spread evenly over the ground from 6 to 47 m around the player.</summary>
    private static List<Prop> HiddenProps(Place place, int count)
    {
        var r = new Random(7);
        return [.. Enumerable.Range(0, count).Select(_ =>
        {
            var d = Math.Sqrt(36 + r.NextDouble() * (47 * 47 - 36));
            var a = r.NextDouble() * Math.PI * 2;
            return place.Add(Math.Cos(a) * d, Math.Sin(a) * d);
        })];
    }

    public static TheoryData<long> RayTimes => [10, 60, 125, 240, 366, 450, 600, 1_100];

    [Theory]
    [MemberData(nameof(RayTimes))]
    public void A_prop_in_view_beside_the_player_is_hit_within_about_a_second_among_600_hidden_ones(long rayMicros)
    {
        using var host = new Hosted(rayMicros);
        HiddenProps(host.Place, 600);
        host.Run(20);
        long worst = 0;
        for (var i = 0; i < 6; i++)
        {
            var beside = host.Place.Add(2, seen: true);
            var took = host.Run(5, () => host.Place.Hits.ContainsKey(beside.Id));
            Assert.True(host.Place.Hits.ContainsKey(beside.Id), $"{rayMicros} us a ray: not hit within 5 s");
            worst = Math.Max(worst, took);
            host.Run(3.17);
        }
        output.WriteLine($"{rayMicros} us a ray: at most {worst} ms");
        Assert.True(worst <= 1_150, $"{rayMicros} us a ray: {worst} ms");
    }

    [Theory]
    [MemberData(nameof(RayTimes))]
    public void Every_hidden_prop_in_reach_gets_its_look_again_and_a_far_one_in_view_is_hit(long rayMicros)
    {
        using var host = new Hosted(rayMicros);
        var hidden = HiddenProps(host.Place, 600);
        var far = host.Place.Add(48, seen: true);
        host.Run(240);
        // two rays a prop; a ray that takes 500 us or more is the only one of its step
        var bound = rayMicros < 500 ? 25_000 : 60_000;
        long Longest(Prop p) => p.MostBetween(host.Player, Place.Start, host.Now);
        var hit = host.Place.Hits.TryGetValue(far.Id, out var at) ? at - Place.Start : long.MaxValue;
        output.WriteLine($"{rayMicros} us a ray: longest without a look {hidden.Max(Longest)} ms, far one in view hit after {hit} ms; " +
                         $"most rays in a step {host.Place.MostStepRays}, most time in a step {host.Place.MostStepMicros} us");
        Assert.True(hit <= bound, $"the prop in view at the far end was hit after {hit} ms");
        Assert.All(hidden, p => Assert.True(Longest(p) <= bound, $"{p.At.DistanceTo(default):0} m: {Longest(p)} ms without a look"));
        // the step keeps to smashing's share: it may go over by the one pair it began
        Assert.True(host.Place.MostStepRays <= Smasher.MaxRaysPerStep);
        if (rayMicros >= 500) Assert.Equal(1, host.Place.MostStepRays);
    }

    [Theory]
    [InlineData(125)]
    [InlineData(600)]
    public void Two_players_who_both_want_every_ray_leave_neither_ones_near_or_far_props_without_a_look(long rayMicros)
    {
        using var host = new Hosted(rayMicros, twoPlayers: true);
        var hidden = HiddenProps(host.Place, 300);
        host.Run(240);
        foreach (var player in new[] { host.Player, host.Second })
        {
            var most = hidden.Max(p => p.MostBetween(player, Place.Start, host.Now));
            output.WriteLine($"{rayMicros} us a ray, player {player}: longest without a look {most} ms");
            Assert.True(most <= 60_000, $"player {player}: {most} ms without a look");
        }
        long worst = 0;
        for (var i = 0; i < 12; i++)
        {
            var beside = host.Place.Add(2, seen: true);
            worst = Math.Max(worst, host.Run(10, () => host.Place.Hits.ContainsKey(beside.Id)));
            host.Run(2.03);
        }
        output.WriteLine($"{rayMicros} us a ray, two players: the one in view beside them hit after at most {worst} ms");
        Assert.True(worst <= 1_150, $"{worst} ms");
    }

    [Theory]
    [InlineData(10)]
    [InlineData(600)]
    public void Four_new_props_each_second_do_not_keep_the_far_one_waiting_forever(long rayMicros)
    {
        using var host = new Hosted(rayMicros);
        var far = host.Place.Add(48, seen: true);
        for (var i = 0; i < 12; i++)
        {
            for (var n = 0; n < 4; n++) host.Place.Add(1 + n, seen: true);
            host.Run(0.95); // replenish just before the next pass, even with step rounding
        }
        Assert.Contains(far.Id, host.Place.Hits.Keys);
        var hits = host.Place.Hits.Values.Order().ToArray();
        for (var i = 4; i < hits.Length; i++) Assert.True(hits[i] - hits[i - 4] >= 1000);
    }

    [Fact]
    public void Other_rays_using_every_other_step_do_not_lock_out_the_same_player()
    {
        using var host = new Hosted(600, twoPlayers: true);
        var props = HiddenProps(host.Place, 90);
        for (var i = 0; i < 2400; i++)
        {
            host.Place.OthersMicros = i % 2 == 0 ? 500 : 0;
            host.Run(0.01); // one server step
        }
        foreach (var player in new[] { host.Player, host.Second })
            Assert.Equal(props.Count, props.Count(p => p.Looks.ContainsKey(player.Value)));
        Assert.Equal(1, host.Place.MostStepRays);
    }

    [Theory]
    [InlineData(10, 8, 100, 4)]
    [InlineData(125, 8, 100, 4)]
    [InlineData(600, 8, 100, 4)]
    [InlineData(1100, 8, 100, 4)]
    [InlineData(600, 16, 50, 4)]
    [InlineData(600, 16, 50, 6)]
    public void Players_share_one_budget_even_when_other_work_spends_most_steps(long rayMicros, int count, int radius, int availableEvery)
    {
        var place = new Place { Now = Place.Start, RayMicros = rayMicros };
        var smash = new Smasher(null!, place, () => place.Now, Table, () => place.Micros);
        var players = Enumerable.Range(1, count).Select(i => new EntityId((uint)i)).ToArray();
        var props = HiddenProps(place, 40);
        props.Add(place.Add(radius - 1)); // exercise the scheduler beyond the 50 m cap, without changing real settings
        var settings = new PersonalSettings { Radius = radius, VisibleOnly = true };
        var limits = new ServerLimits { MaxRadius = radius };
        for (var i = 0; i < count * (availableEvery * 188); i++)
        {
            place.Now += 17;
            place.NewStep();
            place.OthersMicros = i % availableEvery == 0 ? 0 : 500;
            var first = smash.BeginStep(players.Length);
            for (var j = 0; j < players.Length; j++)
            {
                var player = players[(first + j) % players.Length];
                if (i % 60 == 0) smash.Run(player, default, settings, limits);
                else if (smash.Pending(player)) smash.Resume(player, default, settings, limits);
            }
            place.EndStep();
        }
        foreach (var player in players)
            Assert.Equal(props.Count, props.Count(p => p.Looks.ContainsKey(player.Value)));
        Assert.InRange(place.MostStepRays, 1, Smasher.MaxRaysPerStep);
        Assert.True(place.MostStepMicros <= Smasher.RunBudgetMicros + rayMicros);
    }

    [Fact]
    public void A_first_answer_that_used_up_the_step_is_kept_for_the_second_one_in_the_next()
    {
        using var host = new Hosted(rayMicros: 600);
        var hidden = Enumerable.Range(0, 10).Select(i => host.Place.Add(2 + i)).ToList();
        host.Run(20 * StepMs / 1000 + 0.05);
        Assert.All(hidden, p => Assert.Equal((1, 1), (p.Body, p.Above)));
    }

    [Fact]
    public void A_first_answer_is_not_used_once_the_player_has_moved_on()
    {
        long now = 1_000;
        var place = new Place { RayMicros = 600, Now = now };
        var smash = new Smasher(null!, place, () => now, Table, () => place.Micros);
        var prop = place.Add(5);
        var player = new EntityId(1);
        var settings = new PersonalSettings { Radius = 15f, Smash = true, VisibleOnly = true };
        void Step(Action act) { now += 17; place.Now = now; place.NewStep(); smash.BeginStep(1); act(); }
        Step(() => smash.Run(player, default, settings, new ServerLimits()));
        Assert.Equal((1, 0), (prop.Body, prop.Above));
        Step(() => smash.Resume(player, new WorldPosition(1.5, 0, 0), settings, new ServerLimits()));
        Assert.Equal((2, 0), (prop.Body, prop.Above));   // asked anew from there
        Step(() => smash.Resume(player, new WorldPosition(1.6, 0, 0), settings, new ServerLimits()));
        Assert.Equal((2, 1), (prop.Body, prop.Above));
        Assert.Empty(place.Hits);
    }

    [Fact]
    public void Rays_refused_for_a_while_cost_nothing_afterwards()
    {
        using var host = new Hosted(rayMicros: 60);
        HiddenProps(host.Place, 300);
        var beside = host.Place.Add(2, seen: true);
        host.Place.NoRays = true;
        host.Run(30);
        Assert.Empty(host.Place.Hits);
        host.Place.NoRays = false;
        var took = host.Run(5, () => host.Place.Hits.ContainsKey(beside.Id));
        Assert.True(took <= 1_150, $"{took} ms");
    }
}
