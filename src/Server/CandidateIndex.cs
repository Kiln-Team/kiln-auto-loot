// SPDX-License-Identifier: MIT
// Candidate discovery for one scan, shared by all players. World.Find itself is indivisible in Kiln dev.30.6; each
// call, then each live position read, is a separate preparation turn in LootLoop's step budget.
//
// Persistent spatial cache (0.2.39):
// - Every entity within (player.Reach + NearMarginMetres) of any active player is always read live every 100 ms scan.
// - Entities newly added to any component list (or explicitly invalidated) are read live at once.
// - Loose drops, actors, attachments, enemies and unresolved positions stay on the live list at any distance.
// - Far static entities are re-read on a distance-proportional, staggered schedule. When a player walks or fast-
//   travels >= PartitionMoveMetres, cached lists immediately re-partition so newly nearby entities enter NearIds on that
//   very scan and are verified live.
// - While players stand still (moved < PartitionMoveMetres) and a list was not refreshed, StepPrepare checks 100% of
//   NearIds live and advances a round-robin slice over FarIds (sweeping all FarIds every eight scans), avoiding 10 Hz full-list
//   dictionary walks over thousands of distant static props.
// - Component lists reuse their last World.Find snapshot while World.EntityCount is unchanged, no change signal fired,
//   and no player moved >= ListMoveMetres, with a staggered periodic safety refresh (ListRefreshMs).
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

    /// <summary>Player movement that triggers re-partitioning NearIds/FarIds (leaves a 14 m safety buffer).</summary>
    public const double PartitionMoveMetres = 2.0;

    /// <summary>Staggered safety refresh interval for cached World.Find lists when EntityCount and players are still.</summary>
    public const long ListRefreshMs = 2_000;

    /// <summary>Initial staggered refresh window so all 4 lists refresh at least once inside the first second.</summary>
    public const long InitialStaggerWindowMs = 1_000;

    /// <summary>Player movement that triggers an immediate World.Find refresh of cached component lists.</summary>
    public const double ListMoveMetres = 4.0;

    /// <summary>An entity can be reported before it has the component it is found by. This long after a report the lists
    /// are found once more (once for all reports in that time), not only at the next safety refresh.</summary>
    public const long LateComponentMs = 300;

    /// <summary>Distance-scaled far position recheck bounds for static entities.</summary>
    public const long FarMinRecheckMs = 1_000, FarMaxRecheckMs = 15_000;
    public const double FarMsPerMetre = 25.0;

    /// <summary>What comes new onto a list and is first read far away is read again within this time: the place of a new
    /// entity can come a moment after its id. (Not what is on a list's first Find: a whole world at once.)</summary>
    public const long FirstFarRecheckMs = 2_000;

    /// <summary>When that second read is due: in the second half of the time (not before the place had a chance to come),
    /// spread by the id so not all fall into one scan.</summary>
    public static long FirstFarRecheck(uint id, long interval)
    {
        var half = Math.Min(interval, FirstFarRecheckMs) / 2;
        return half + (long)(id * 2654435761u % (ulong)half);
    }
    public const long PruneEveryMs = 10_000;
    public const long PruneStaleMs = 15_000;

    /// <summary>Fraction of FarIds swept per 100 ms scan while players stand still (1/8 = full sweep every ~0.8 s).</summary>
    private const int FarSweepSlices = 8;

    private struct PosEntry
    {
        public WorldPosition Pos;
        public bool HasPos;
        public bool WasFar;
        public bool Mobile;
        public long NextReadMs;
        public long LastReadScan;
        public long LastSeenMs;
    }

    private sealed class Found
    {
        public readonly List<(EntityId Id, WorldPosition At)> Near = [];
        public readonly List<EntityId> Ids = [];
        public readonly List<EntityId> NearIds = [];
        public readonly List<EntityId> FarIds = [];
        public HashSet<EntityId> CurrSet = [];
        public HashSet<EntityId> PrevSet = [];
        public readonly List<(WorldPosition At, double Reach)> LastPlayerPositions = [];
        public readonly List<(WorldPosition At, double Reach)> PartitionPlayerPositions = [];
        public int LastEntityCount = -1;
        public long NextFindMs;
        public int StaggerSlot;
        public int FarCursor;
        public bool HasIds;
        public bool PartitionValid;
        public bool Ready;
    }

    private readonly Dictionary<EntityId, PosEntry> _positions = new();
    private readonly Dictionary<string, Found> _near = new(StringComparer.Ordinal);
    private readonly List<(WorldPosition At, double Reach, double ReachSq, double NearSq)> _reach = [];
    private readonly List<EntityId> _pruneBuf = [];
    private Found? _prepFound;
    private bool _prepFull;
    private int _prepIndex;
    private int _prepFarRemaining;
    private int _prepCheap;
    private bool _prepIsEnemy;
    private bool _prepLater;   // the list was found before: what has no position yet came into the world since
    private long _scanNumber;
    private long _nowMs;
    private long _lastPruneMs;
    private int _entityCount = -1;
    private int _nextStaggerSlot;
    private bool _dirty;
    private long? _againMs;   // when the lists are found once more after a report (LateComponentMs)

    /// <summary>This step's World.Find calls and position reads, with their individual and total times.</summary>
    public int Finds, Reads, Entities;
    public long FindMicros, ReadMicros, SlowestFind, SlowestRead;

    /// <summary>Told of each entity that is on a list now and was not on that list's last one (0.2.40): what is known of
    /// it is read anew.</summary>
    public Action<EntityId>? NewOnList { get; set; }

    /// <summary>Marks cached component lists dirty so the next scan refreshes them via World.Find.</summary>
    public void MarkDirty() => _dirty = true;

    // An in-flight scan can still be using a list. Let it finish and re-find before using it again.
    public void DiscardPositions()
    {
        _positions.Clear();
        _dirty = true;
    }

    /// <summary>Marks cached component lists dirty and forces an immediate live position read for <paramref name="id"/>.</summary>
    public void InvalidateEntity(EntityId id)
    {
        _dirty = true;
        _againMs ??= clock.NowMs + LateComponentMs;
        _positions.Remove(id);
    }

    /// <summary>Starts a scan: updates player reach/near bands and world entity count while preserving the far cache.</summary>
    public void Begin(List<(WorldPosition At, double Reach)> players)
    {
        if (players.Count == 0)
        {
            if (_near.Count != 0) Reset();
            return;
        }
        _scanNumber++;
        _nowMs = clock.NowMs;
        _entityCount = game.EntityCount();
        if (_againMs is { } again && _nowMs >= again)
        {
            _againMs = null;
            _dirty = true;
        }

        foreach (var found in _near.Values)
        {
            // A paused player (or disabled component list) must not consume a dirty signal.
            if (_dirty || !found.Ready) found.NextFindMs = 0;
            found.Near.Clear();
            found.Ready = false;
        }
        _dirty = false;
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
                if (_nowMs - entry.LastSeenMs > PruneStaleMs) _pruneBuf.Add(id);
            for (var i = 0; i < _pruneBuf.Count; i++) _positions.Remove(_pruneBuf[i]);
            _pruneBuf.Clear();
        }
        _prepFound = null;
        _prepFull = false;
        _prepIndex = _prepFarRemaining = _prepCheap = 0;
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
        _prepFull = false;
        _prepIndex = _prepFarRemaining = _prepCheap = 0;
        _prepIsEnemy = false;
        _scanNumber = 0;
        _nowMs = 0;
        _lastPruneMs = 0;
        _entityCount = -1;
        _nextStaggerSlot = 0;
        _dirty = false;
        _againMs = null;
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
                       _entityCount < 0 ||
                       _entityCount != found.LastEntityCount ||
                       _nowMs >= found.NextFindMs ||
                       PlayersMoved(found.LastPlayerPositions, ListMoveMetres);

        _prepFound = found;
        _prepIndex = 0;
        _prepCheap = 0;
        _prepLater = found.HasIds;
        _prepIsEnemy = string.Equals(component, LootLoop.EnemyComponent, StringComparison.Ordinal);

        if (!needFind)
        {
            Entities += found.Ids.Count;
            if (!found.PartitionValid || PlayersMoved(found.PartitionPlayerPositions, PartitionMoveMetres))
            {
                BeginFullPartition(found);
            }
            else
            {
                _prepFull = false;
                var farCount = found.FarIds.Count;
                _prepFarRemaining = farCount == 0 ? 0 : Math.Min(farCount, Math.Max(CheapTurn, (farCount + FarSweepSlices - 1) / FarSweepSlices));
            }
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
            if (!hadIds || found.PrevSet.Contains(id)) continue;
            NewOnList?.Invoke(id);
            if (_positions.TryGetValue(id, out var old) && old.LastReadScan != _scanNumber) _positions.Remove(id);
        }
        found.LastEntityCount = _entityCount;
        SnapshotPlayers(found.LastPlayerPositions);
        found.NextFindMs = hadIds
            ? _nowMs + ListRefreshMs
            : _nowMs + ((found.StaggerSlot % 4) + 1) * (InitialStaggerWindowMs / 4);
        found.HasIds = true;
        BeginFullPartition(found);
        return true;
    }

    private void BeginFullPartition(Found found)
    {
        _prepFull = true;
        _prepIndex = 0;
        _prepFarRemaining = 0;
        found.NearIds.Clear();
        found.FarIds.Clear();
        found.FarCursor = 0;
        found.PartitionValid = false;
    }

    /// <summary>Advances one bounded turn of position reads for the active component: returns after each fresh position
    /// read or <see cref="CheapTurn"/> cached checks. Returns true while more candidates remain, false when done.</summary>
    public bool StepPrepare()
    {
        var found = _prepFound;
        if (found is null) return false;
        if (_prepFull) return StepPrepareFull(found);
        return StepPrepareFast(found);
    }

    private bool StepPrepareFull(Found found)
    {
        var ids = found.Ids;
        var near = found.Near;
        while (_prepIndex < ids.Count)
        {
            var id = ids[_prepIndex++];
            var read = ProcessCandidate(id, near, out var isNearBand);
            if (isNearBand) found.NearIds.Add(id);
            else found.FarIds.Add(id);
            if (read || ++_prepCheap >= CheapTurn)
            {
                _prepCheap = 0;
                return true;
            }
        }
        SnapshotPlayers(found.PartitionPlayerPositions);
        found.PartitionValid = true;
        _prepFound = null;
        return false;
    }

    private bool StepPrepareFast(Found found)
    {
        var near = found.Near;
        var nearIds = found.NearIds;
        while (_prepIndex < nearIds.Count)
        {
            var id = nearIds[_prepIndex++];
            var read = ProcessCandidate(id, near, out var isNearBand);
            if (!isNearBand) found.PartitionValid = false;
            if (read || ++_prepCheap >= CheapTurn)
            {
                _prepCheap = 0;
                return true;
            }
        }

        var farIds = found.FarIds;
        var farCount = farIds.Count;
        while (_prepFarRemaining > 0 && farCount > 0)
        {
            if (found.FarCursor >= farCount) found.FarCursor = 0;
            var id = farIds[found.FarCursor++];
            _prepFarRemaining--;
            var read = ProcessCandidate(id, near, out var isNearBand);
            if (isNearBand) found.PartitionValid = false;
            if (read || ++_prepCheap >= CheapTurn)
            {
                _prepCheap = 0;
                return true;
            }
        }

        _prepFound = null;
        return false;
    }

    /// <summary>Evaluates one candidate id against the position cache; returns true if a live PositionOf call ran.</summary>
    private bool ProcessCandidate(EntityId id, List<(EntityId Id, WorldPosition At)> near, out bool isNearBand)
    {
        ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_positions, id, out var exists);
        entry.LastSeenMs = _nowMs;

        // An enemy can also occur on a loot list. Promote the shared entry even on a duplicate read.
        if (_prepIsEnemy) entry.Mobile = true;
        if (exists && entry.LastReadScan == _scanNumber)
        {
            if (entry.HasPos && InReach(entry.Pos)) near.Add((id, entry.Pos));
            isNearBand = entry.Mobile || !entry.HasPos || InNearBand(entry.Pos);
            return false;
        }

        if (_entityCount >= 0 && exists && !entry.Mobile && entry.HasPos && _nowMs < entry.NextReadMs && !InNearBand(entry.Pos))
        {
            isNearBand = false;
            return false;
        }

        var wasFar = exists && entry.WasFar;
        var t0 = micros();
        var at = game.PositionOf(id);
        var spent = micros() - t0;
        ReadMicros += spent;
        SlowestRead = Math.Max(SlowestRead, spent);
        Reads++;

        entry.LastReadScan = _scanNumber;
        if (at is { } p)
        {
            if (entry.HasPos && entry.Pos != p) entry.Mobile = true;
            entry.Pos = p;
            entry.HasPos = true;
            var minExcess = MinExcessDistance(p);
            if (minExcess <= 1e-6)
            {
                near.Add((id, p));
                entry.WasFar = false;
                entry.NextReadMs = _nowMs;
                isNearBand = true;
            }
            else if (minExcess <= NearMarginMetres || entry.Mobile || _entityCount < 0)
            {
                entry.WasFar = false;
                entry.NextReadMs = _nowMs;
                isNearBand = true;
            }
            else
            {
                // Only classify an entity when it first enters the far cache. Recheck on its staggered
                // refresh too, in case a previously stationary object has been attached to a moving one.
                entry.Mobile = game.MayMove(id);
                var interval = Math.Clamp((long)(minExcess * FarMsPerMetre), FarMinRecheckMs, FarMaxRecheckMs);
                entry.NextReadMs = wasFar
                    ? _nowMs + interval
                    : !exists && _prepLater ? _nowMs + FirstFarRecheck(id.Value, interval)
                    : _nowMs + 1 + (long)(((ulong)id.Value * 2654435761u) % (ulong)interval);
                entry.WasFar = !entry.Mobile;
                isNearBand = entry.Mobile;
            }
        }
        else
        {
            entry.HasPos = false;
            entry.WasFar = false;
            isNearBand = true;   // a new entity's transform may arrive a step after its id
        }
        return true;
    }

    private bool PlayersMoved(List<(WorldPosition At, double Reach)> last, double thresholdMetres)
    {
        if (last.Count != _reach.Count) return true;
        var moveSq = thresholdMetres * thresholdMetres;
        for (var i = 0; i < _reach.Count; i++)
        {
            var cur = _reach[i].At;
            if (_reach[i].Reach != last[i].Reach) return true;
            var prev = last[i].At;
            double dx = cur.X - prev.X, dy = cur.Y - prev.Y, dz = cur.Z - prev.Z;
            if (dx * dx + dy * dy + dz * dz >= moveSq) return true;
        }
        return false;
    }

    private void SnapshotPlayers(List<(WorldPosition At, double Reach)> dst)
    {
        dst.Clear();
        if (dst.Capacity < _reach.Count) dst.Capacity = _reach.Count;
        for (var i = 0; i < _reach.Count; i++) dst.Add((_reach[i].At, _reach[i].Reach));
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
