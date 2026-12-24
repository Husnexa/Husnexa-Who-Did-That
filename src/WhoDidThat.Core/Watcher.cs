using System.Runtime.InteropServices;

namespace WhoDidThat.Core;

/// <summary>Runs all the watching and keeps a short list of what happened. Everything stays in memory.</summary>
public sealed class Watcher : IDisposable
{
    readonly CancellationTokenSource _stop = new();
    readonly List<Happening> _list = [];
    readonly ManualResetEventSlim _ready = new();
    uint _pumpThread;

    public ProcessTable Processes { get; } = new();
    public ChoiceWatch Choice { get; } = new();
    public WindowWatch Windows { get; }
    public SoundWatch Sounds { get; }
    public SoundSuspects Suspects { get; init; } = new();
    public event Action<Happening>? Happened;

    public Blocks Blocks { get; }
    public ExactNames Exact { get; }

    /// <summary>Another program file for <see cref="Exact"/>, for tests. Normally the app itself.</summary>
    public string? ListenWith { init => Exact.Program = value ?? Exact.Program; }
    Thread? _sound;

    /// <param name="save">Called whenever something about the blocks has to be remembered.</param>
    public Watcher(Options? options = null, Action? save = null)
    {
        Blocks = new(options ?? new(), save ?? (() => { }));
        Windows = new(Processes, Choice, Add, Named, Blocks);
        Sounds = new(Processes, Add, Blocks);
        Blocks.SoundsChanged += Sounds.LookAgain;
        Exact = new(Asked);
        Sounds.SystemStarts += () => _early = LookNow(DateTime.Now, false);
    }

    public void Start()
    {
        Processes.Refresh();
        Run("windows", () =>
        {
            _pumpThread = GetCurrentThreadId();
            Windows.Start();
            Choice.ListenToMouse();
            _ready.Set();
            while (GetMessage(out var m, 0, 0, 0) > 0)
            {
                if (m.Message == 0xFF) Choice.Take(m.L, m.Time);
                if (m.Message == 0x113 && !Windows.Tick()) KillTimer(0, m.W);
                DispatchMessage(m);
            }
        });
        _sound = Run("sound", () => Sounds.Run(_stop.Token));
        Run("choice", () => { while (!_stop.IsCancellationRequested) { Choice.Sample(); Thread.Sleep(25); } });
        Run("processes", () => { 
            while (!_stop.IsCancellationRequested)
            {
                Processes.Refresh();
                var now = DateTime.Now;
                if (Sounds.Enabled && now - _lastRing > TimeSpan.FromSeconds(1)) Suspects.Ordinary(Processes.Traces(null));
                Thread.Sleep(1000);
            }
        });
        _ready.Wait(5000);
    }

    static Thread Run(string name, Action work)
    {
        var t = new Thread(() => work()) { IsBackground = true, Name = name };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
        return t;
    }

    DateTime _lastRing;
    sealed record Look(DateTime Time, bool ByWindows, Dictionary<int, Trace> Traces);
    volatile Look? _early;

    /// <summary>How long before the sound was heard its look was taken, for the probe.</summary>
    public double LastLead { get; private set; }

    /// <summary>
    /// Must be quick: the traces fade as programs go on working. taskhostw.exe is Windows' own player: it begins threads as
    /// soon as a program asks. When a program plays the sound itself, the first thread of the sound engine (audiodg.exe)
    /// marks the moment instead.
    /// </summary>
    Look? LookNow(DateTime heard, bool guess)
    {
        _lastRing = heard;
        Processes.Refresh();
        var since = heard.AddMilliseconds(-450);
        var player = Processes.FirstThread("taskhostw.exe", since);
        var moment = player ?? Processes.FirstThread("audiodg.exe", since);
        if (moment == null && !guess) return null;
        return new(DateTime.Now, player != null, Processes.Traces(moment ?? heard.AddMilliseconds(-60)));
    }

    Happening WithSuspects(Happening h)
    {
        var early = _early;
        _early = null;
        var look = early != null && (h.Time - early.Time).TotalMilliseconds is > -50 and < 400 ? early : LookNow(h.Time, true)!;
        LastLead = (h.Time - look.Time).TotalMilliseconds;
        var hasSound = look.Traces.Where(t => look.ByWindows ? t.Value.Ran.Count > 0 : t.Value.NewThreads > 0).Select(t => t.Key).Where(p => look.ByWindows ? Processes.HasSound(p) : ProcessTable.CanPlay(p)).ToHashSet();
        if (!look.ByWindows) foreach (int pid in look.Traces.Keys.Where(p => !hasSound.Contains(p)).ToList()) look.Traces.Remove(pid);
        return h with { Sure = false, Suspects = Suspects.Ring(h.Time, look.ByWindows, look.Traces, hasSound) };
    }

    /// <summary>The program of a black window became certain: earlier entries about that window are put right.</summary>
    void Named(nint window, ProcessFacts who)
    {
        lock (_list)
            for (int i = 0; i < _list.Count; i++)
                if (_list[i].Window == window && !_list[i].Sure) _list[i] = _list[i] with { Who = who, Sure = true };
    }

    readonly List<(ProcessFacts Who, DateTime Time, bool Player)> _asked = [];

    /// <summary>
    /// Windows' own record says who asked its player for a sound. It can come before or after the sound was heard. A sound
    /// that nobody heard, because it was silent, stays without an entry.
    /// </summary>
    /// <param name="player">False when the program opened the sound service itself, which it may also do for a sound of its own.</param>
    void Asked(int pid, DateTime time, bool player)
    {
        if (pid == Environment.ProcessId || Processes.Find(pid) is not { } who || Processes.IsPartOfSound(who)) return;
        // Services of Windows take part in every sound.
        if (!player && who.Exe.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase)) return;
        lock (_list)
        {
            _asked.RemoveAll(a => time - a.Time > TimeSpan.FromSeconds(10));
            _asked.Add((who, time, player));
            for (int i = _list.Count - 1; i >= 0 && _list[i].Time > time.AddSeconds(-1); i--)
                if (_list[i].Kind == Kind.SystemSound && (_list[i].Who == null || !_list[i].Sure)) _list[i] = WithAsker(_list[i]);
        }
        if (player) Task.Delay(1500).ContinueWith(_ => Second(who, time));
    }

    /// <summary>One sound right after another is heard as a single long one. The record still tells them apart.</summary>
    void Second(ProcessFacts who, DateTime time)
    {
        lock (_list)
        {
            if (_list.Exists(h => h.Kind == Kind.SystemSound && h.Who == who && Fits(time, h.Time))) return;
            if (!_list.Exists(h => h.Kind == Kind.SystemSound && h.Who != null && h.Who != who && h.Time <= time.AddSeconds(1.2) && time - h.Time < TimeSpan.FromSeconds(1.5))) return;
        }
        Add(new(time, Kind.SystemSound, who, "asked during another sound"));
    }

    Happening WithAsker(Happening h)
    {
        var near = _asked.Where(a => Fits(a.Time, h.Time)).ToList();
        if (near.Exists(a => a.Player)) return h with { Who = near.Where(a => a.Player).MaxBy(a => a.Time).Who, Sure = true };
        // Nobody asked the player, and exactly one program began to play by itself.
        return near.Select(a => a.Who).Distinct().Count() == 1 ? h with { Who = near[0].Who, Sure = false } : h;
    }

    /// <summary>Asked first, heard a little later. A speaker that has to wake up takes longer.</summary>
    public static bool Fits(DateTime asked, DateTime heard) => (heard - asked).TotalMilliseconds is > -30 and < 1200;

    void Add(Happening h)
    {
        if (h.Kind == Kind.SystemSound && h.Who == null) h = WithSuspects(h);
        // A sound whose program is known teaches which others wake up at every sound.
        else if (h.Kind == Kind.Sound && LookNow(h.Time, false) is { } look) Suspects.Known(h.Who?.Pid ?? 0, look.Traces);
        lock (_list)
        {
            if (h.Kind == Kind.SystemSound && h.Who == null) h = WithAsker(h);
            _list.Add(h);
            _list.RemoveAll(x => h.Time - x.Time > TimeSpan.FromMinutes(65));
            if (_list.Count > 2000) _list.RemoveRange(0, 500);
        }
        Happened?.Invoke(h);
    }

    public List<Happening> Since(DateTime from) { lock (_list) return _list.Where(h => h.Time >= from && !Blocks.Handled(h)).ToList(); }

    /// <summary>Takes back what an app that is no longer running had switched off.</summary>
    public void Lift()
    {
        Processes.Refresh();
        Blocks.Rest();
        Run("sound", Sounds.Lift).Join(5000);
    }

    bool _over;

    /// <summary>Also called when Windows shuts down or the app fails, on whichever thread that is.</summary>
    public void Dispose()
    {
        if (_over) return;
        _over = true;
        _stop.Cancel();
        Exact.Dispose();
        Blocks.Rest(true);
        if (Thread.CurrentThread == _sound) Sounds.Lift(); else _sound?.Join(3000);
        if (_pumpThread != 0) PostThreadMessage(_pumpThread, 0x12, 0, 0);
    }

    struct Msg { public nint Hwnd; public uint Message; public nint W, L; public uint Time; public int X, Y; }
    [DllImport("user32")] static extern int GetMessage(out Msg m, nint h, uint a, uint b);
    [DllImport("user32")] static extern bool PostThreadMessage(uint thread, uint m, nint w, nint l);
    [DllImport("user32")] static extern nint DispatchMessage(in Msg m);
    [DllImport("user32")] static extern bool KillTimer(nint h, nint id);
    [DllImport("kernel32")] static extern uint GetCurrentThreadId();
}
