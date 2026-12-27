// SPDX-License-Identifier: MIT
using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;
using KilnAutoLoot.Server;

namespace KilnAutoLoot.Offline.LootServerTests;

public sealed class PickupDemandTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly KilnHarness _kiln = new();
    private readonly LoopRig _rig = new();
    private readonly LootServer _server;
    private readonly ModConfig<ServerSettings> _config;
    private readonly object _decisions;

    public PickupDemandTests()
    {
        _kiln.Step(2);
        // The kit includes the real dispatcher but leaves the native walk-over producer off by default.
        _decisions = _kiln.Decisions.GetType().GetProperty("Model", Private)!.GetValue(_kiln.Decisions)!;
        SupportPickup(true);
        _kiln.Capabilities.Override("events.pickup", true);
        _server = new LootServer(_rig.Data);
        _config = (ModConfig<ServerSettings>)Activator.CreateInstance(typeof(ModConfig<ServerSettings>), Private,
            binder: null, args: [null, "pickup-demand", ConfigKind.Server], culture: null)!;
        Set("_config", _config);
        Set("_loop", _rig.Loop);
        Set("_started", true);
        Set("_running", true);
        Set("_enabled", true);
        Set("_looting", true);
    }

    private void SupportPickup(bool on) =>
        _decisions.GetType().GetField("SupportedHookKinds")!.SetValue(_decisions, on ? 1UL << 2 : 0UL);

    private void Set(string field, object value) => typeof(LootServer).GetField(field, Private)!.SetValue(_server, value);
    private T Handler<T>(string name) where T : Delegate =>
        typeof(LootServer).GetMethod(name, Private)!.CreateDelegate<T>(_server);
    private void Sync() => Handler<Action>("SyncPickupHolds")();

    private static PersonalSettings Cut() => new() { FellTrees = true, TreesWithSkipped = SkippedTrees.CutDown, SkipList = "=Twigs" };
    private static PersonalSettings Salvage() => new() { SalvageRules = "all:legendary" };
    private static bool Canceled(EntityId player) => Events.Post(new ItemPickingUpEvent(new DecisionId(1, 1),
        new EventEntityKey(player.Value, false, 0, 1, 1, 1), new EventEntityKey(100, false, 0, 2, 0, 0),
        new ItemId(1), 1, null, 1)).Canceled;

    [Fact]
    public void Host_change_after_Pre_sync_covers_the_first_pickup_and_releases_the_last_hold() => _kiln.Run(() =>
    {
        Sync();
        Assert.False(Events.HasSubscribers<ItemPickingUpEvent>());
        _server.SetLocalPersonal(_rig.Player, Cut());
        Assert.True(Canceled(_rig.Player));
        Assert.False(Canceled(new EntityId(2)));
        _server.SetLocalPersonal(_rig.Player, new PersonalSettings());
        Assert.False(Canceled(_rig.Player));
        Assert.False(Events.HasSubscribers<ItemPickingUpEvent>());
    });

    [Fact]
    public void Remote_preset_and_host_salvage_share_one_listener_until_both_stop() => _kiln.Run(() =>
    {
        var guest = _rig.Game.AddPlayer();
        _rig.Loop.QueuePersonal(guest, SettingsJson.Write(Cut()), []);
        Handler<Action>("ApplySettings")();
        Assert.True(Canceled(guest));
        _server.SetLocalPersonal(_rig.Player, Salvage());
        _rig.Clock.NowMs += LootLoop.SettingsGapMs;
        _rig.Loop.QueuePersonal(guest, SettingsJson.Write(new PersonalSettings()), []);
        Handler<Action>("ApplySettings")();
        Assert.False(Canceled(guest));
        Assert.True(Events.HasSubscribers<ItemPickingUpEvent>());
        _server.Stop();
        Assert.False(Events.HasSubscribers<ItemPickingUpEvent>());
    });

    [Fact]
    public void Server_limits_take_effect_before_the_next_pickup() => _kiln.Run(() =>
    {
        _rig.Loop.SetPersonal(_rig.Player, Cut());
        Sync();
        Assert.True(Canceled(_rig.Player));
        _config.Value.Limits.AllowFelling = false;
        Handler<Action<ConfigChangedEvent>>("OnConfigChanged")(default!);
        Assert.False(Canceled(_rig.Player));
        _config.Value.Limits.AllowFelling = true;
        Handler<Action<ConfigChangedEvent>>("OnConfigChanged")(default!);
        Assert.True(Canceled(_rig.Player));
    });

    [Fact]
    public void Failed_first_subscription_can_recover_and_a_retired_listener_is_replaced() => _kiln.Run(() =>
    {
        SupportPickup(false);
        _rig.Loop.SetPersonal(_rig.Player, Cut());
        Sync();
        Assert.False(Events.HasSubscribers<ItemPickingUpEvent>());
        SupportPickup(true);
        _rig.Loop.SetPersonal(_rig.Player, new PersonalSettings());
        Sync();
        _rig.Loop.SetPersonal(_rig.Player, Cut());
        Sync();
        Assert.True(Canceled(_rig.Player));
        var sub = (EventSubscription)typeof(LootServer).GetField("_pickupSubscription", Private)!.GetValue(_server)!;
        sub.Dispose();
        Sync();
        Assert.True(Canceled(_rig.Player));
    });

    [Fact]
    public void Defaults_follow_join_settling_leave_and_world_stop()
    {
        _rig.Loop.Leave(_rig.Player);
        _config.Value.Defaults = Salvage();
        _rig.Loop.Configure(_config.Value);
        var player = _kiln.Players.Join("Guest", position: new WorldPosition(0, 0, 0));
        _kiln.Step();
        _kiln.Run(() =>
        {
            var guest = Kiln.Players.Find(player.Entity)!;
            Handler<Action<Player>>("OnJoined")(guest);
            Assert.True(Events.HasSubscribers<ItemPickingUpEvent>());
            Handler<Action<Player>>("OnLeft")(guest);
            Assert.False(Events.HasSubscribers<ItemPickingUpEvent>());
            _config.Value.Defaults = Cut();
            _rig.Loop.Configure(_config.Value);
            Handler<Action<Player>>("OnJoined")(guest);
            _rig.Loop.Scan();
            Assert.False(Canceled(guest.Entity));
            _rig.Clock.NowMs += LootLoop.SettingsWaitMs;
            Sync();
            Assert.True(Canceled(guest.Entity));
            _server.SetLocalPersonal(guest.Entity, Cut());
            Handler<Action<string>>("StopWorld")("test");
            Assert.False(Events.HasSubscribers<ItemPickingUpEvent>());
            Assert.Null(typeof(LootServer).GetField("_hostPersonal", Private)!.GetValue(_server));
        });
    }

    [Fact]
    public void The_first_event_when_an_installed_hook_recovers_uses_the_current_rule() => _kiln.Run(() =>
    {
        _server.SetLocalPersonal(_rig.Player, Cut());
        _kiln.Capabilities.Override("events.pickup", false);
        Sync();
        Assert.False(Canceled(_rig.Player));
        Assert.True(Events.HasSubscribers<ItemPickingUpEvent>());
        _kiln.Capabilities.Override("events.pickup", true);
        Assert.True(Canceled(_rig.Player));
    });

    [Fact]
    public void An_unavailable_producer_can_subscribe_on_the_first_Pre_that_allows_it() => _kiln.Run(() =>
    {
        _kiln.Capabilities.Override("events.pickup", false);
        _server.SetLocalPersonal(_rig.Player, Cut());
        Assert.False(Events.HasSubscribers<ItemPickingUpEvent>());
        _kiln.Capabilities.Override("events.pickup", true);
        Sync();
        Assert.True(Canceled(_rig.Player));
    });

    [Fact]
    public void A_missing_native_entity_watch_uses_live_scans_and_leaves_no_listener() => _kiln.Run(() =>
    {
        var count = Handler<Func<int>>("DiscoveryCount");
        Assert.Equal(-1, count());
        Assert.Equal(-1, count());
        _server.Stop();
        Assert.False(Events.HasSubscribers<EntityJoinLevelEvent>());
        Assert.False(Events.HasSubscribers<EntityDeathEvent>());
    });

    public void Dispose()
    {
        try { _kiln.Run(_server.Stop); }
        finally { _kiln.Dispose(); }
    }
}
