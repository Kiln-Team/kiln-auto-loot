// SPDX-License-Identifier: MIT
// Whose line of sight the loot loop checks when the game lets in fewer rays than there are targets (0.2.40). No game calls.
namespace KilnAutoLoot.Server;

/// <summary>The game lets every mod's and creature's rays in until a server step has cast 64 or spent 500 us on them, and
/// one takes 60 us to 1.6 ms on players' PCs. While a scan's rays reach every target that wants one, this does nothing:
/// each is asked again when its last answer is <see cref="LootLoop.SightCacheMs"/> old. When they do not, the next scan
/// asks only for the most urgent of those left waiting, as many as got an answer in this one, instead of beginning again at
/// the nearest, whose answers have run out by then (up to 0.2.39 a pickup in plain view behind enough hidden ones was never
/// looked at). Most scans favour nearby and newly visible targets. Every fourth contested scan goes by time waiting
/// first, so even a continual supply of nearby drops or visible but empty chests cannot crowd out the far end.</summary>
internal sealed class SightTurns
{
    /// <summary>A target never looked at yet, or in view the last time, counts as waiting this much longer: what just
    /// dropped or is about to be taken goes before what was hidden a moment ago.</summary>
    public const long FirstLookMs = 20_000;
    /// <summary>A target's wait counts for less the farther it is: at this many metres half as much as beside the player.</summary>
    private const double HalfAtMetres = 5;
    /// <summary>How many more server steps a scan may take for rays the game refused in one: the steps between two scans
    /// are smashing's.</summary>
    private const int MoreSteps = 2;
    private int _turn;

    private readonly List<(double Urgency, long Since, uint Player, ulong Key)> _waiting = [];
    private readonly HashSet<(uint Player, ulong Key)> _chosen = [];
    // Only the previous scan's waiters. Churn elsewhere must not wipe out a stationary player's place in line.
    private readonly Dictionary<(uint Player, ulong Key), long> _since = new();
    private long _now;
    private int _answered, _moreSteps;
    private bool _refused, _stepSpent;

    /// <summary>A target that wants a ray. <paramref name="AnsweredMs"/>: when it last got an answer (null: never);
    /// <paramref name="Seen"/>: that answer was "in view".</summary>
    public readonly record struct Want(uint Player, ulong Key, long? AnsweredMs, bool Seen, double Metres);

    /// <summary>A scan starts: who may ask in it follows from the last one.</summary>
    public void Begin()
    {
        _chosen.Clear();
        _since.Clear();
        if (_waiting.Count > 0)
        {
            // Refused: as many as the game let in. Not refused: all who were chosen had their answer, so try more.
            var room = _refused ? Math.Max(1, _answered) : 2 * _answered + 1;
            _turn = (_turn + 1) % 4;
            if (room < _waiting.Count)
            {
                if (_turn == 0)
                    _waiting.Sort(static (a, b) => a.Since != b.Since ? a.Since.CompareTo(b.Since) : b.Urgency.CompareTo(a.Urgency));
                else _waiting.Sort(static (a, b) => b.Urgency.CompareTo(a.Urgency));
            }
            foreach (var w in _waiting)
            {
                var key = (w.Player, w.Key);
                _since[key] = w.Since;
                if (_chosen.Count < room) _chosen.Add(key);
            }
            _waiting.Clear();
        }
        else _turn = 0;
        _answered = _moreSteps = 0;
        _refused = false;
    }

    /// <summary>A server step of the scan starts: the game lets rays in again.</summary>
    public void Step(long now)
    {
        _now = now;
        _stepSpent = false;
    }

    /// <summary>The game lets no more rays in during this server step.</summary>
    public bool StepSpent => _stepSpent;

    /// <summary>Whether the target may ask now; when not, it waits. <paramref name="nextStep"/>: it asks again in the next
    /// server step, before the scan goes on.</summary>
    public bool May(in Want want, out bool nextStep)
    {
        nextStep = false;
        if (_chosen.Count > 0 && !_chosen.Contains((want.Player, want.Key)))
        {
            Wait(want);
            return false;
        }
        if (!_stepSpent) return true;
        nextStep = Refused(want, stepSpent: true);
        return false;
    }

    public void Answered(in Want want)
    {
        _answered++;
        _since.Remove((want.Player, want.Key));
    }

    /// <summary>The game did not let the ray in. <paramref name="stepSpent"/>: nor any other in this step. True: the target
    /// asks again in the next step, before the scan goes on (only one that was chosen, and a few times a scan).</summary>
    public bool Refused(in Want want, bool stepSpent)
    {
        _refused = true;
        _stepSpent |= stepSpent;
        if (_chosen.Count > 0 && _moreSteps < MoreSteps)
        {
            _moreSteps++;
            return true;
        }
        Wait(want);
        return false;
    }

    private void Wait(in Want want)
    {
        var since = _since.GetValueOrDefault((want.Player, want.Key), _now);
        var last = want.AnsweredMs ?? since;
        if (want.AnsweredMs is null || want.Seen) last -= FirstLookMs;
        _waiting.Add(((_now - last) / (want.Metres + HalfAtMetres), since, want.Player, want.Key));
    }

    public void Reset()
    {
        _waiting.Clear();
        _chosen.Clear();
        _since.Clear();
        _turn = 0;
        _answered = _moreSteps = 0;
        _refused = _stepSpent = false;
    }
}
