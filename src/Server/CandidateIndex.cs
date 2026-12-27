// SPDX-License-Identifier: MIT
// Candidate discovery for one scan, shared by all players. World.Find itself is indivisible in Kiln dev.30.6; each
// call, then each live position read, is a separate preparation turn in LootLoop's step budget.
//
// Persistent spatial cache (0.2.39):
// - Every entity within (player.Reach + NearMarginMetres) of any active player is always read live every 100 ms scan.
// - Entities newly added to any component list (or explicitly invalidated, e.g. on EntityDeathEvent) are read live at once.
// - Far entities keep their cached position and are re-read on a distance-proportional, staggered schedule
//   ([FarMinRecheckMs..FarMaxRecheckMs], faster for EnemyComponent when EnemyPause is on). When a player walks or fast-
//   travels near a cached entity, its cached position immediately enters the near band and is verified live on that scan.
// - Component lists reuse their last World.Find snapshot while World.EntityCount is unchanged, no change event fired,
//   and no player moved >= ListMoveMetres, with a staggered periodic safety refresh (ListRefreshMs) so silent swaps are
//   still bounded.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Kiln;
using KilnAutoLoot.Core;

namespace KilnAutoLoot.Server;

internal sealed class CandidateIndex(IGame game, IClock clock, Func<long> micros)
{
    /// <summary>Candidates looked at without a game call before the turn ends anyway (a few microseconds of work).</summary>
    public const int CheapTurn = 64;

    /// <summary>Buffer beyond each player's reach where entity positions are always read live every scan.</summary>
    public const double NearMarginMetres = 16.0;

    /// <summary>Staggered safety refresh interval for cached World.Find lists when EntityCount and players are still.</summary>
    public const long ListRefreshMs = 1_000;

    /// <summary>Player movement that triggers an immediate World.Find refresh of cached component lists.</summary>
    public const double ListMoveMetres = 4.0;

    /// <summary>Distance-scaled far position recheck bounds (normal lists vs EnemyComponent for EnemyPause).</summary>
    public const long FarMinRecheckMs = 1_000, FarMaxRecheckMs = 5_000;
    public const long EnemyFarMinRecheckMs = 500, EnemyFarMaxRecheckMs = 2_000;
    public const double FarMsPerMetre = 35.0, EnemyFarMsPerMetre = 25.0;
    public const long NoPosRecheckMs = 2_000;
    public const long PruneEveryMs = 5_000;

    private struct PosEntry
    {
        public WorldPosition Pos;
        public bool HasPos;
        public bool WasFar;
        public bool Invalidated;
        public long NextReadMs;
        public long LastReadScan;
        public long LastSeenMs;
    }

    private sealed class Found
    {
        public readonly List<(EntityId Id, WorldPosition At)> Near = [];
        public readonly List<EntityId> Ids = [];
        public HashSet<EntityId> CurrSet = [];
        public HashSet<EntityId> PrevSet = [];
        public readonly List<WorldPosition> LastPlayerPositions = [];
        public int LastEntityCount = -1;
        public long NextFindMs;
        public int StaggerSlot;
        public bool HasIds;
        public bool Ready;
    }

    private readonly Dictionary<EntityId, PosEntry> _positions = new();
    private readonly Dictionary<string, Found> _near = new(StringComparer.Ordinal);
    private readonly List<(WorldPosition At, double Reach, double ReachSq, double NearSq)> _reach = [];
    private readonly List<EntityId> _pruneBuf = [];
    private Found? _prepFound;
    private List<EntityId>? _prepIds;
    private int _prepIndex;
    private int _prepCheap;
    private bool _prepIsEnemy;
    private long _scanNumber;
    private long _nowMs;
    private long _lastPruneMs;
    private int _entityCount = -1;
    private int _nextStaggerSlot;
    private bool _dirty;
    private bool _scanDirty;

    /// <summary>This step's World.Find calls and position reads, with their individual and total times.</summary>
    public int Finds, Reads, Entities;
    public long FindMicros, ReadMicros, SlowestFind, SlowestRead;

    /// <summary>Marks cached component lists dirty so the next scan refreshes them via World.Find.</summary>
    public void MarkDirty() => _dirty = true;

    /// <summary>Marks cached component lists dirty and forces an immediate live position read for <paramref name="id"/>.</summary>
    public void InvalidateEntity(EntityId id)
    {
        _dirty = true;
        if (id.IsNone) return;
        ref var entry = ref CollectionsMarshal.GetValueRefOrNullRef(_positions, id);
        if (!Unsafe.IsNullRef(ref entry)) entry.Invalidated = true;
    }

    /// <summary>Starts a scan: updates player reach/near bands and world entity count while preserving the far cache.</summary>
    public void Begin(List<(WorldPosition At, double Reach)> players)
    {
        _scanNumber++;
        _nowMs = clock.NowMs;
        _entityCount = game.EntityCount();
        _scanDirty = _dirty;
        _dirty = false;

        foreach (var found in _near.Values)
        {
            found.Near.Clear();
            found.Ready = false;
        }
        _reach.Clear();
        for (var i = 0; i < players.Count; i++)
        {
            var r = players[i].Reach + 1e-6;
            var near = players[i].Reach + NearMarginMetres;
            _reach.Add((players[i].At, players[i].Reach, r * r, near * near));
        }
        if (_positions.Count > 0 && _nowMs - _lastPruneMs >= PruneEveryMs)
        {
            _lastPruneMs = _nowMs;
            _pruneBuf.Clear();
            foreach (var (id, entry) in _positions)
                if (_nowMs - entry.LastSeenMs > PruneEveryMs) _pruneBuf.Add(id);
            for (var i = 0; i < _pruneBuf.Count; i++) _positions.Remove(_pruneBuf[i]);
            _pruneBuf.Clear();
        }
        _prepFound = null;
        _prepIds = null;
        _prepIndex = _prepCheap = 0;
        _prepIsEnemy = false;
        Step();
    }

    public void Step()
    {
        Finds = Reads = Entities = 0;
        FindMicros = ReadMicros = SlowestFind = SlowestRead = 0;
    }

    public void Reset()
    {
        _positions.Clear();
        _near.Clear();
        _reach.Clear();
        _pruneBuf.Clear();
        _prepFound = null;
        _prepIds = null;
        _prepIndex = _prepCheap = 0;
        _prepIsEnemy = false;
        _scanNumber = 0;
        _nowMs = 0;
        _lastPruneMs = 0;
        _entityCount = -1;
        _nextStaggerSlot = 0;
        _dirty = false;
        _scanDirty = false;
        Step();
    }

    /// <summary>Begins preparing <paramref name="component"/> (runs World.Find = one bounded turn when a refresh is due,
    /// otherwise reuses the cached list). Returns true if World.Find ran so the caller treats it as one bounded turn.</summary>
    public bool StartPrepare(string component)
    {
        if (!_near.TryGetValue(component, out var found))
            _near[component] = found = new Found { StaggerSlot = _nextStaggerSlot++ };
        if (found.Ready) return false;
        found.Ready = true;
        found.Near.Clear();

        var needFind = !found.HasIds ||
                       _scanDirty ||
                       _entityCount < 0 ||
                       _entityCount != found.LastEntityCount ||
                       _nowMs >= found.NextFindMs ||
                       PlayersMoved(found.LastPlayerPositions);

        _prepFound = found;
        _prepIndex = 0;
        _prepCheap = 0;
        _prepIsEnemy = string.Equals(component, LootLoop.EnemyComponent, StringComparison.Ordinal);

        if (!needFind)
        {
            Entities += found.Ids.Count;
            _prepIds = found.Ids;
            return false;
        }

        var t0 = micros();
        var ids = game.Find(component);
        var spent = micros() - t0;
        FindMicros += spent;
        SlowestFind = Math.Max(SlowestFind, spent);
        Finds++;
        Entities += ids.Count;

        var hadIds = found.HasIds;
        (found.PrevSet, found.CurrSet) = (found.CurrSet, found.PrevSet);
        found.CurrSet.Clear();
        found.Ids.Clear();
        if (found.Ids.Capacity < ids.Count) found.Ids.Capacity = ids.Count;
        for (var i = 0; i < ids.Count; i++)
        {
            var id = ids[i];
            found.Ids.Add(id);
            found.CurrSet.Add(id);
            if (hadIds && !found.PrevSet.Contains(id))
            {
                ref var entry = ref CollectionsMarshal.GetValueRefOrNullRef(_positions, id);
                if (!Unsafe.IsNullRef(ref entry)) entry.Invalidated = true;
            }
        }
        found.LastEntityCount = _entityCount;
        SnapshotPlayers(found.LastPlayerPositions);
        found.NextFindMs = hadIds
            ? _nowMs + ListRefreshMs
            : _nowMs + ((found.StaggerSlot % 4) + 1) * (ListRefreshMs / 4);
        found.HasIds = true;
        _prepIds = found.Ids;
        return true;
    }

    /// <summary>Advances one bounded turn of position reads for the active component: returns after each fresh position
    /// read or <see cref="CheapTurn"/> cached checks. Returns true while more candidates remain, false when done.</summary>
    public bool StepPrepare()
    {
        var ids = _prepIds;
        var found = _prepFound;
        if (ids is null || found is null) return false;
        var near = found.Near;
        while (_prepIndex < ids.Count)
        {
            var id = ids[_prepIndex++];
            ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_positions, id, out var exists);
            entry.LastSeenMs = _nowMs;

            if (exists && entry.LastReadScan == _scanNumber)
            {
                if (entry.HasPos && InReach(entry.Pos)) near.Add((id, entry.Pos));
                if (++_prepCheap >= CheapTurn)
                {
                    _prepCheap = 0;
                    return true;
                }
                continue;
            }

            var needRead = !exists ||
                           entry.Invalidated ||
                           (!entry.HasPos
                               ? _nowMs >= entry.NextReadMs
                               : (InNearBand(entry.Pos) || _nowMs >= entry.NextReadMs));

            if (!needRead)
            {
                if (++_prepCheap >= CheapTurn)
                {
                    _prepCheap = 0;
                    return true;
                }
                continue;
            }

            var wasFar = exists && entry.WasFar;
            var t0 = micros();
            var at = game.PositionOf(id);
            var spent = micros() - t0;
            ReadMicros += spent;
            SlowestRead = Math.Max(SlowestRead, spent);
            Reads++;

            entry.LastReadScan = _scanNumber;
            entry.Invalidated = false;
            if (at is { } p)
            {
                entry.Pos = p;
                entry.HasPos = true;
                var minExcess = MinExcessDistance(p);
                if (minExcess <= 1e-6)
                {
                    near.Add((id, p));
                    entry.WasFar = false;
                    entry.NextReadMs = _nowMs;
                }
                else if (minExcess <= NearMarginMetres)
                {
                    entry.WasFar = false;
                    entry.NextReadMs = _nowMs;
                }
                else
                {
                    var interval = FarRecheckIntervalMs(minExcess, _prepIsEnemy);
                    entry.NextReadMs = wasFar
                        ? _nowMs + interval
                        : _nowMs + 1 + (long)(((ulong)id.Value * 2654435761u) % (ulong)interval);
                    entry.WasFar = true;
                }
            }
            else
            {
                entry.HasPos = false;
                entry.WasFar = false;
                entry.NextReadMs = _nowMs + NoPosRecheckMs;
            }
            _prepCheap = 0;
            return true;
        }
        _prepIds = null;
        _prepFound = null;
        return false;
    }

    private static long FarRecheckIntervalMs(double excessMetres, bool isEnemy) => isEnemy
        ? Math.Clamp((long)(excessMetres * EnemyFarMsPerMetre), EnemyFarMinRecheckMs, EnemyFarMaxRecheckMs)
        : Math.Clamp((long)(excessMetres * FarMsPerMetre), FarMinRecheckMs, FarMaxRecheckMs);

    private bool PlayersMoved(List<WorldPosition> last)
    {
        if (last.Count != _reach.Count) return true;
        const double moveSq = ListMoveMetres * ListMoveMetres;
        for (var i = 0; i < _reach.Count; i++)
        {
            var cur = _reach[i].At;
            var prev = last[i];
            double dx = cur.X - prev.X, dy = cur.Y - prev.Y, dz = cur.Z - prev.Z;
            if (dx * dx + dy * dy + dz * dz >= moveSq) return true;
        }
        return false;
    }

    private void SnapshotPlayers(List<WorldPosition> dst)
    {
        dst.Clear();
        if (dst.Capacity < _reach.Count) dst.Capacity = _reach.Count;
        for (var i = 0; i < _reach.Count; i++) dst.Add(_reach[i].At);
    }

    private bool InReach(WorldPosition p)
    {
        for (var i = 0; i < _reach.Count; i++)
        {
            var r = _reach[i];
            double dx = p.X - r.At.X, dy = p.Y - r.At.Y, dz = p.Z - r.At.Z;
            if (dx * dx + dy * dy + dz * dz <= r.ReachSq) return true;
        }
        return false;
    }

    private bool InNearBand(WorldPosition p)
    {
        for (var i = 0; i < _reach.Count; i++)
        {
            var r = _reach[i];
            double dx = p.X - r.At.X, dy = p.Y - r.At.Y, dz = p.Z - r.At.Z;
            if (dx * dx + dy * dy + dz * dz <= r.NearSq) return true;
        }
        return false;
    }

    private double MinExcessDistance(WorldPosition p)
    {
        var minExcess = double.PositiveInfinity;
        for (var i = 0; i < _reach.Count; i++)
        {
            var r = _reach[i];
            double dx = p.X - r.At.X, dy = p.Y - r.At.Y, dz = p.Z - r.At.Z;
            var d2 = dx * dx + dy * dy + dz * dz;
            if (d2 <= r.ReachSq) return 0.0;
            var excess = Math.Sqrt(d2) - r.Reach;
            if (excess < minExcess) minExcess = excess;
        }
        return minExcess;
    }

    /// <summary>The candidates of <paramref name="component"/> within some player's reach (after its Prepare); a
    /// List, so a foreach over it allocates nothing.</summary>
    public List<(EntityId Id, WorldPosition At)> Near(string component) => _near[component].Near;
}
