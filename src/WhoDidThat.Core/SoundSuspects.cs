namespace WhoDidThat.Core;

/// <summary>
/// What one process was doing at a moment. For each thread that last ran near it: how many clock ticks (15.6 ms) later
/// its wait began, and how many ticks before the reading that was. And how many threads the process began just then.
/// </summary>
public sealed record Trace(IReadOnlyList<(int Thread, int Tick, int Age)> Ran, int NewThreads);

/// <param name="Streak">At how many of the last sounds in a row this program was awake.</param>
/// <param name="Known">The other programs have been watched long enough to know how often each is awake anyway.</param>
public sealed record Suspect(int Pid, double Share, int Streak, bool Known)
{
    /// <summary>A wrong name is worse than none. After a single sound the others must be known well.</summary>
    public bool CanBeNamed => Share >= (Streak >= 2 ? 0.95 : 0.97) && (Known || Streak >= 3);
}

/// <summary>
/// Windows plays its own sounds for other programs and does not say for which. The program that asked was awake at
/// that very moment. Each thread that was awake is compared with how often it is awake anyway, and repeats of the
/// sound leave fewer and fewer programs. Pure logic, no Windows calls.
/// </summary>
public class SoundSuspects
{
    const double Fade = 0.998, Other = 0.3;

    /// <summary>The one who asked may not have been seen at all. A program has to be clearly more likely than that.</summary>
    const double Somebody = 50;

    static readonly TimeSpan Memory = TimeSpan.FromMinutes(15);

    readonly object _lock = new();
    readonly Dictionary<long, (double Sum, int At)> _threads = [], _starts = [];
    readonly List<Past> _rings = [];

    sealed class Past(DateTime time, bool byWindows, IReadOnlyDictionary<int, Trace> traces)
    {
        public DateTime Time => time;
        public bool ByWindows => byWindows;
        public IReadOnlyDictionary<int, Trace> Traces => traces;

        /// <summary>The program that was named for this sound. It says nothing about others any more.</summary>
        public int? By;
    }

    readonly Dictionary<int, double> _wakes = [], _threadWakes = [];

    /// <summary>
    /// When the wait of the program that asked begins, measured in ticks after Windows' own player. Mostly in the same tick,
    /// or a little later when the program goes on working. On a busy PC the player itself comes late.
    /// </summary>
    static double Asked(int tick) => tick switch { 0 => 0.7, 1 => 0.15, -1 => 0.08, 2 => 0.05, -2 => 0.03, _ => 0.015 };
    double _looks, _known;
    int _at;

    /// <summary>A look at an ordinary moment without a sound.</summary>
    public virtual void Ordinary(IReadOnlyDictionary<int, Trace> traces)
    {
        lock (_lock)
        {
            // Old looks fade, so a program that becomes busy is soon known as busy.
            _at++;
            _looks = _looks * Fade + 1;
            foreach (var (pid, t) in traces)
            {
                foreach (var (thread, _, age) in t.Ran)
                {
                    // A busy thread has always just run, so each age is counted by itself.
                    var (part, width) = Part(age);
                    Count(_threads, thread * 8L + part, 1.0 / width);
                    Count(_threads, thread * 8L + 7, 0.1);
                }
                if (t.NewThreads > 0) Count(_starts, pid, 1);
            }
            if (_at % 600 != 0) return;
            foreach (var map in new[] { _threads, _starts })
                foreach (long old in map.Where(x => _at - x.Value.At > 2000).Select(x => x.Key).ToList()) map.Remove(old);
        }
    }

    /// <summary>
    /// A sound came from a program that is known. Others that were awake then, such as volume controls and browsers, may
    /// wake up at every sound; they are no suspects just for that.
    /// </summary>
    public virtual void Known(int sender, IReadOnlyDictionary<int, Trace> traces)
    {
        lock (_lock)
        {
            _known = _known * 0.98 + 1;
            foreach (var map in new[] { _wakes, _threadWakes })
                foreach (int key in map.Keys.ToList()) if ((map[key] *= 0.98) < 0.01) map.Remove(key);
            foreach (var (pid, t) in traces)
            {
                if (pid == sender || t.Ran.Count == 0) continue;
                // Awake by chance some ticks beside the sound is not awake because of it.
                _wakes[pid] = _wakes.GetValueOrDefault(pid) + t.Ran.Max(x => Asked(x.Tick)) / Asked(0);
                foreach (var x in t.Ran) _threadWakes[x.Thread] = _threadWakes.GetValueOrDefault(x.Thread) + Asked(x.Tick) / Asked(0);
            }
        }
    }

    static (int Part, int Width) Part(int age) => age switch { <= 2 => (age, 1), <= 5 => (3, 3), _ => (4, 4) };

    void Count(Dictionary<long, (double Sum, int At)> map, long key, double much) => map[key] = (Sum(map, key) + much, _at);
    double Sum(Dictionary<long, (double Sum, int At)> map, long key) => map.TryGetValue(key, out var v) ? v.Sum * Math.Pow(Fade, _at - v.At) : 0;

    /// <summary>How much more likely this wait is for the program that asked than for one that is just awake.</summary>
    /// <param name="atSounds">How often the whole program wakes at sounds of others.</param>
    double Weight((int Thread, int Tick, int Age) x, double atSounds, bool hasSound)
    {
        double asked = Asked(x.Tick), usual = (Math.Max(Sum(_threads, x.Thread * 8L + Part(x.Age).Part), Sum(_threads, x.Thread * 8L + 7) * 0.5) + 0.04) / (_looks + 0.5);
        // One part that is awake now and then says little about the other parts. Only a program that wakes at nearly every sound
        // is doubted as a whole, and so is a program of sound.
        if (!hasSound) atSounds = Math.Max(_threadWakes.GetValueOrDefault(x.Thread) / (_known + 1), 0.5 * Math.Pow(atSounds, 3));
        return asked / Math.Max(usual, atSounds * asked / Asked(0));
    }

    /// <param name="hasSound">Programs with the sound part of Windows loaded. Until known sounds show otherwise, they may wake at every sound.</param>
    /// <param name="byWindows">Windows' own player made the sound. Otherwise the program played it itself and began a thread for it.</param>
    public virtual List<Suspect> Ring(DateTime time, bool byWindows, IReadOnlyDictionary<int, Trace> traces, IReadOnlySet<int> hasSound)
    {
        lock (_lock)
        {
            _rings.RemoveAll(r => time - r.Time > Memory);
            _rings.Add(new(time, byWindows, traces));
            var rings = _rings.Where(r => r.ByWindows == byWindows).TakeLast(6).Reverse().ToList();
            var scores = new Dictionary<int, double>();
            foreach (var (pid, now) in traces)
            {
                if (!Hit(now, byWindows)) continue;
                var then = rings.Skip(1).Where(r => r.By == null || r.By == pid).Select(r => r.Traces.GetValueOrDefault(pid)).ToList();
                double score;
                if (byWindows)
                {
                    bool has = hasSound.Contains(pid);
                    double wakes = _wakes.GetValueOrDefault(pid), atSounds = has ? (wakes + 0.5) / (_known + 1) : wakes / (_known + 1);
                    // The same thread each time is the strongest sign. An earlier sound may have come from another program.
                    score = now.Ran.Max(x => Math.Log(Weight(x, atSounds, has)) + Before(then.Select(t => t == null ? 1 :
                        t.Ran.Where(y => y.Thread == x.Thread).Select(y => Weight(y, atSounds, has)).DefaultIfEmpty(0).Max())));
                }
                else
                {
                    double usual = (Sum(_starts, pid) + 0.15) / (_looks + 0.5);
                    score = Math.Log(0.95 / usual) + Before(then.Select(t => t == null ? 1 : t.NewThreads > 0 ? 0.7 / usual : 0));
                }
                scores[pid] = score;
            }
            if (scores.Count == 0) return [];
            double top = scores.Values.Max(), sum = scores.Values.Sum(s => Math.Exp(s - top)) + Somebody * Math.Exp(-top);
            var list = scores.Select(s => new Suspect(s.Key, Math.Exp(s.Value - top) / sum,
                rings.Where(r => r.By == null || r.By == s.Key).TakeWhile(r => r.Traces.TryGetValue(s.Key, out var t) && Hit(t, byWindows)).Count(), _looks >= 60)).OrderByDescending(s => s.Share).Take(5).ToList();
            if (list[0].CanBeNamed)
            {
                int by = list[0].Pid;
                foreach (var r in rings.Where(r => r.By == null && r.Traces.TryGetValue(by, out var t) && Hit(t, byWindows)))
                {
                    r.By = by;
                    Known(by, r.Traces);
                }
            }
            return list;

            // Sounds that were not heard from this program may have been from another one, so together they count only a little.
            static double Before(IEnumerable<double> weights)
            {
                double hits = 0, misses = 0;
                foreach (double w in weights) if (w > Other) hits += Math.Log(w); else misses += Math.Log(Other);
                return hits + Math.Max(misses, Math.Log(0.1));
            }
        }
    }

    static bool Hit(Trace t, bool byWindows) => byWindows ? t.Ran.Count > 0 : t.NewThreads > 0;
}
