// SPDX-License-Identifier: MIT
// When the game's blasts are looked up (0.2.40). In every player's report with a line about it the look came before Kiln
// had read the game's data, found nothing and was the only one: "Bombs and explosive arrows mine" gave nothing.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;

namespace KilnAutoLoot.Offline.BlastMiningTests;

public sealed class BlastStartTests
{
    /// <summary>As Kiln's own data: before it is ready no template is found; the handler runs at each load and reload,
    /// and at the next step when the data is ready already.</summary>
    private sealed class FakeKiln : IBlastKiln
    {
        private sealed class Handle(Action gone) : IDisposable { public void Dispose() => gone(); }
        public int AvailabilityChecks;
        public bool Available { get { AvailabilityChecks++; return field; } set; } = true;
        public bool Ready { get; set; }
        public bool ProgramsThere = true;
        public float Radius = 2.5f;
        public uint SpawnProgram = 1;
        public Action? Handler;
        public int Hooks, Attached, Open, Looks;
        public void OnReady(Action handler) { Hooks++; Handler = handler; }
        public void DataReady() { Ready = true; Handler?.Invoke(); }
        public (Guid Template, Guid Program)? Template(string name)
        {
            Looks++;
            if (!Ready) return null;
            var i = Array.IndexOf(BlastCatalog.DigNames, name);
            if (i < 0) i = 10 + Array.IndexOf(BlastCatalog.ExplosionNames, name);
            return (new Guid(i + 1, 0, 0, new byte[8]), new Guid(i + 50, 0, 0, new byte[8]));
        }
        public (uint Program, float Radius) Dig(string name) =>
            ProgramsThere ? (7u, Radius) : throw new InvalidOperationException($"{name}: no unique radius config");
        public uint IdOf(Guid program) => SpawnProgram;
        public BlastWatch Attach(uint program, string native, NativeStage stage, NativeWrapHandler handler)
        {
            Attached++; Open++;
            return new BlastWatch(new Handle(() => Open--), () => "active");
        }
        public IEnumerable<IDisposable> Follow(Action<CellBox> edited, Action<BuildEvent> built) => [];
    }

    private sealed class FakeWorld : IBlastWorld
    {
        public CellBox BoxAround(WorldPosition at, double half) => default;
        public Voxel[]? Read(CellBox box) => null;
        public int Checks;
        public string? MaterialsMissing() { Checks++; return Missing; }
        public string? Missing;
        public (uint Item, int CellsPerItem)? Yield(byte m) => null;
        public void Give(EntityId p, uint item, int count, Action<int> given) { }
        public bool Drop(uint item, int count, WorldPosition at) => true;
        public BlastPlayerSession? Session(EntityId p) => null;
        public Guid? TemplateOf(EntityId e) => null;
    }

    private const string Observing = "blast mining: observing 5 blast programs and 5 explosions; vanilla digs are untouched";
    private const int All = 7;   // five explosions, before and after a dig
    private readonly FakeKiln _kiln = new();
    private readonly List<string> _lines = [];
    private readonly BlastMining _mining;
    public BlastStartTests() => _mining = new BlastMining(_lines.Add, new FakeWorld(), _kiln);

    [Fact]
    public void The_blasts_are_followed_once_the_game_data_is_ready_after_the_worlds_start()
    {
        Assert.Equal(BlastMining.WaitingLine, _mining.Start());
        for (var i = 0; i < 60; i++) _mining.Step();
        Assert.False(_mining.Taking);
        _kiln.DataReady();                       // a second later, as in the player's log
        Assert.Equal([Observing], _lines);
        Assert.True(_mining.Taking);
        Assert.Equal(All, _kiln.Open);
    }

    [Fact]
    public void Data_that_is_ready_at_the_start_is_used_at_once_and_said_once()
    {
        _kiln.Ready = true;
        Assert.Equal(Observing, _mining.Start());
        _kiln.DataReady();                       // Kiln calls at the next step
        Assert.Empty(_lines);
        Assert.Equal(All, _kiln.Attached);       // and nothing is attached twice
        Assert.True(_mining.Taking);
    }

    [Fact]
    public void A_reload_takes_the_new_values_and_says_nothing_new()
    {
        _kiln.Ready = true;
        _mining.Start();
        _mining.SetPlayers([16u]);
        _kiln.Radius = 4;
        _kiln.DataReady();
        Assert.Equal(2 * All, _kiln.Attached);
        Assert.Equal(All, _kiln.Open);
        Assert.Empty(_lines);
        Assert.Equal([16u], _mining.Players);    // the players' choice stays
    }

    [Fact]
    public void A_reload_that_changes_only_the_runtime_program_ids_replaces_old_observers()
    {
        _kiln.Ready = true;
        _mining.Start();
        _kiln.SpawnProgram++;
        _kiln.DataReady();
        Assert.Equal(2 * All, _kiln.Attached);
        Assert.Equal(All, _kiln.Open);
    }

    [Fact]
    public void A_program_the_game_registers_later_is_found_later()
    {
        _kiln.ProgramsThere = false;
        _mining.Start();
        _kiln.DataReady();
        Assert.Contains("no unique radius config", Assert.Single(_lines));
        _kiln.ProgramsThere = true;
        for (var i = 0; i < BlastMining.RetrySteps; i++) _mining.Step();
        Assert.Equal(Observing, _lines[^1]);
        Assert.True(_mining.Taking);
    }

    [Fact]
    public void Looks_that_find_nothing_come_to_an_end()
    {
        _kiln.ProgramsThere = false;
        _mining.Start();
        _kiln.DataReady();
        for (var i = 0; i < 20 * BlastMining.RetrySteps; i++) _mining.Step();
        var looks = _kiln.Looks;
        for (var i = 0; i < 5 * BlastMining.RetrySteps; i++) _mining.Step();
        Assert.Equal(looks, _kiln.Looks);
        Assert.Single(_lines);
    }

    [Fact]
    public void A_reload_gets_its_own_bounded_retries_after_the_previous_programs_never_arrived()
    {
        _kiln.ProgramsThere = false;
        _mining.Start();
        _kiln.DataReady();
        for (var i = 0; i < 10 * BlastMining.RetrySteps; i++) _mining.Step();
        _kiln.DataReady(); // data packs reloaded, programs still registering
        _kiln.ProgramsThere = true;
        for (var i = 0; i < BlastMining.RetrySteps; i++) _mining.Step();
        Assert.True(_mining.Taking);
        Assert.Equal(All, _kiln.Open);
    }

    [Fact]
    public void After_the_world_nothing_is_followed_and_the_next_world_asks_again()
    {
        _mining.Start();
        _kiln.DataReady();
        _mining.Stop();
        Assert.Equal(0, _kiln.Open);
        _kiln.DataReady();                       // no world of ours
        Assert.Equal(0, _kiln.Open);
        _kiln.Ready = false;
        Assert.Equal(BlastMining.WaitingLine, _mining.Start());
        _kiln.DataReady();
        Assert.Equal(All, _kiln.Open);
        Assert.Equal(1, _kiln.Hooks);
    }

    [Fact]
    public void An_unavailable_material_table_is_not_requested_every_step_forever()
    {
        _kiln.Ready = true;
        var world = new FakeWorld { Missing = "not available" };
        var mining = new BlastMining(_lines.Add, world, _kiln);
        mining.Start();
        for (var i = 0; i < 20 * BlastMining.RetrySteps; i++) mining.Step();
        Assert.InRange(world.Checks, 1, 1 + BlastMining.RetryLooks);
        Assert.False(mining.Taking);
        world.Missing = null;
        _kiln.DataReady();
        Assert.True(mining.Taking);
        Assert.Equal(All, _kiln.Attached);
    }

    [Fact]
    public void A_Kiln_that_cannot_follow_the_game_says_so_and_is_not_asked()
    {
        _kiln.Available = false;
        Assert.Contains("off in this world", _mining.Start());
        var checks = _kiln.AvailabilityChecks;
        for (var i = 0; i < 2 * BlastMining.RetrySteps; i++) _mining.Step();
        Assert.Equal(checks, _kiln.AvailabilityChecks);
        Assert.Equal(0, _kiln.Looks);
        Assert.Empty(_lines);
    }
}
