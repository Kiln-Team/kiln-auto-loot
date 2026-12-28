// SPDX-License-Identifier: MIT
// kiln.log's line per player with the switches in effect, through the server part's own step.
using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnAutoLoot.Core;
using KilnAutoLoot.Server;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class StateLineTests : IDisposable
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly KilnHarness _kiln = new();
    private readonly LoopRig _rig = new();
    private readonly LootServer _server;
    private readonly List<string> _lines = [];
    private readonly TickHandler _tick;
    private readonly TickClock _clock;

    public StateLineTests()
    {
        _kiln.Step(2);
        _server = new LootServer(_rig.Data);
        void Set(string name, object value) => typeof(LootServer).GetField(name, Flags)!.SetValue(_server, value);
        Set("_config", Activator.CreateInstance(typeof(ModConfig<ServerSettings>), Flags, binder: null,
            args: [null, "state", ConfigKind.Server], culture: null)!);
        Set("_loop", _rig.Loop);
        Set("_state", new StateLines(_lines.Add));
        Set("_running", true);
        Set("_enabled", true);
        Set("_looting", true);
        _tick = typeof(LootServer).GetMethod("OnTick", Flags)!.CreateDelegate<TickHandler>(_server);
        _clock = (TickClock)typeof(LootServer).GetField("_clock", Flags)!.GetValue(_server)!;
    }

    public void Dispose() => _kiln.Dispose();

    private void Run(double seconds) => _kiln.Run(() =>
    {
        for (var i = 0; i < seconds * 60; i++)
        {
            _clock.Advance(1000.0 / 60);
            _rig.Clock.NowMs += 16;
            _tick(default);
        }
    });

    private void Hand(PersonalSettings s, string? profile = null) => _kiln.Run(() => _server.SetLocalPersonal(_rig.Player, s, profile));

    [Fact]
    public void One_line_at_the_start_and_one_after_each_change_without_the_counter_log()
    {
        Hand(new PersonalSettings { Looting = false, Radius = 50 }, "mine");
        Run(5);
        Assert.Equal(["state: player 1: looting off, smashing on, ground loot on, stones on, visible only on, radius 50 m, " +
                      "corpses only off, profile \"My settings\", gather focus off, only list off"], _lines);
        Hand(new PersonalSettings { Radius = 50, ItemFilter = FilterMode.Only, OnlyList = "Twigs" }, "wood");
        Run(5);
        Assert.Equal(2, _lines.Count);
        Assert.Contains("looting on", _lines[1]);
        Assert.Contains("profile \"Wood & sticks\"", _lines[1]);
        Assert.Contains("only list on", _lines[1]);
        Run(60);
        Assert.Equal(2, _lines.Count);
    }

    [Fact]
    public void A_slider_being_dragged_gives_one_line()
    {
        Hand(new PersonalSettings());
        Run(5);
        for (var r = 16; r <= 50; r++)
        {
            Hand(new PersonalSettings { Radius = r });
            Run(0.25);
        }
        Run(5);
        Assert.Equal(2, _lines.Count);
        Assert.Contains("radius 50 m", _lines[1]);
    }

    [Fact]
    public void The_same_state_again_gives_no_line()
    {
        Hand(new PersonalSettings());
        Run(5);
        Hand(new PersonalSettings { Looting = false });
        Run(1);
        Hand(new PersonalSettings());                      // back within two seconds
        Run(5);
        Hand(new PersonalSettings { SkipNotice = false });   // not in the line
        Run(5);
        Assert.Single(_lines);
    }

    [Fact]
    public void A_custom_profile_can_contain_private_text_that_must_stay_out_of_the_report()
    {
        Hand(new PersonalSettings(), "private text 123456789");
        Run(5);
        Assert.DoesNotContain("private text", Assert.Single(_lines));
        Assert.DoesNotContain("123456789", _lines[0]);
    }

    [Fact]
    public void The_state_line_numbers_players_locally_instead_of_printing_an_entity_id()
    {
        var guest = new EntityId(790020);
        _kiln.Run(() => _server.SetLocalPersonal(guest, new PersonalSettings()));
        Run(5);
        Assert.StartsWith("state: player 1: ", Assert.Single(_lines));
        Assert.DoesNotContain("790020", _lines[0]);
    }

    [Fact]
    public void A_profile_name_cannot_start_a_line_of_its_own()
    {
        Hand(new PersonalSettings(), "a\nstate: player 2: \"b\"");
        Run(5);
        Assert.Contains("profile \"custom\"", Assert.Single(_lines));
        Assert.DoesNotContain("player 2", _lines[0]);
    }

    [Fact]
    public void A_guest_seen_first_by_the_scan_gets_the_defaults_line_without_a_settings_message()
    {
        _rig.Game.AddPlayer();
        Run(15);
        Assert.Contains("profile not known here", Assert.Single(_lines));
        Run(15);
        Assert.Single(_lines);
    }

    [Fact]
    public void A_guest_without_settings_of_their_own_gets_a_line_after_the_wait_for_them()
    {
        var state = new StateLines(_lines.Add);
        state.Changed(new EntityId(7), 0, LootLoop.SettingsWaitMs);
        state.Step(LootLoop.SettingsWaitMs - 1, _ => "x");
        Assert.Empty(_lines);
        state.Step(LootLoop.SettingsWaitMs, _ => "x");
        Assert.Equal(["x"], _lines);
        state.Changed(new EntityId(7), 20_000);
        state.Left(new EntityId(7));
        state.Step(60_000, _ => "y");
        Assert.Single(_lines);
        Assert.Contains("profile not known here, gather focus \"Twigs\"",
            state.Text(new EntityId(7), new PersonalSettings(), null, "\"Twigs\""));
    }
}
