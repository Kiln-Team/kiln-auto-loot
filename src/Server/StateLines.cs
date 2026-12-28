// SPDX-License-Identifier: MIT
using System.Globalization;
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

/// <summary>kiln.log, also without the counter log: one line per player with the switches that decide what is picked up
/// and smashed, at the player's first settings in a world and after each change (0.2.40). Until then a player's report
/// did not say whether Auto Loot was on at all. A change is written once nothing changed for <see cref="QuietMs"/>, so a
/// slider being dragged gives one line; a line that says the same as the player's last one is left out. Tick thread.</summary>
internal sealed class StateLines(Action<string> line)
{
    public const long QuietMs = 2_000;

    private readonly Dictionary<EntityId, long> _due = new();
    private readonly Dictionary<EntityId, string> _said = new();
    private readonly List<EntityId> _now = [];
    private readonly Dictionary<EntityId, int> _numbers = new();
    private int _lastNumber;

    /// <summary>The player's settings, profile or focus may be others now. <paramref name="waitMs"/>: for a player who just
    /// joined, whose game may still send its own settings.</summary>
    public void Changed(EntityId player, long nowMs, long waitMs = QuietMs) => _due[player] = nowMs + waitMs;

    /// <summary>A scan, the starting player list or a window message can precede Joined. Don't postpone a line
    /// that is already due, especially when personal settings arrived first.</summary>
    public void FirstSeen(EntityId player, long nowMs)
    {
        if (!_said.ContainsKey(player)) _due.TryAdd(player, nowMs + LootLoop.SettingsWaitMs);
    }

    public void Left(EntityId player)
    {
        _due.Remove(player);
        _said.Remove(player);
        _numbers.Remove(player);
    }

    public void Clear()
    {
        _due.Clear();
        _said.Clear();
        _numbers.Clear();
        _lastNumber = 0;
    }

    /// <summary>Each server step; free while nothing changed.</summary>
    public void Step(long nowMs, Func<EntityId, string?> text)
    {
        if (_due.Count == 0) return;
        _now.Clear();
        foreach (var (player, at) in _due)
            if (nowMs >= at) _now.Add(player);
        foreach (var player in _now)
        {
            _due.Remove(player);
            if (text(player) is not { } t || (_said.TryGetValue(player, out var last) && last == t)) continue;
            _said[player] = t;
            line(t);
        }
    }

    /// <summary>The line. <paramref name="s"/>: the settings in effect, after the server's limits. <paramref name="profile"/>:
    /// null when this server does not know it (a guest's profiles stay in their own game).</summary>
    public string Text(EntityId player, PersonalSettings s, string? profile, string? focus)
    {
        // These numbers are local to this world's log. Never print a player or entity id here.
        if (!_numbers.TryGetValue(player, out var number)) _numbers[player] = number = ++_lastNumber;
        static string On(bool b) => b ? "on" : "off";
        return string.Create(CultureInfo.InvariantCulture,
            $"state: player {number}: looting {On(s.Looting)}, smashing {On(s.Smash)}, ground loot {On(s.GroundLoot)}, " +
            $"stones {On(s.Stones)}, visible only {On(s.VisibleOnly)}, radius {s.Radius:0.#} m, corpses only {On(s.CorpsesOnly)}, " +
            $"profile {(profile is null ? "not known here" : $"\"{LootServer.SkipText(profile)}\"")}, " +
            $"gather focus {focus ?? "off"}, only list {On(s.ItemFilter == FilterMode.Only)}");
    }
}
