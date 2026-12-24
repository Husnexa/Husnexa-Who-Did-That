using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WhoDidThat.Core;

public sealed record ProcessFacts(int Pid, int ParentPid, DateTime Started, string Exe, string? Path, string? Command, string Name);

/// <summary>
/// Remembers every process seen in the last minutes, so a program that has already closed can still be named.
/// Command lines stay in memory only; of a blocked one the options keep a fingerprint.
/// </summary>
public sealed unsafe class ProcessTable
{
    static readonly TimeSpan Keep = TimeSpan.FromMinutes(65);
    readonly object _lock = new();
    readonly Dictionary<(int Pid, long Created), ProcessFacts> _all = [];
    readonly Dictionary<int, ProcessFacts> _latest = [];
    readonly Dictionary<(int Pid, long Created), DateTime> _lastSeen = [];
    readonly Dictionary<int, int> _threads = [];
    byte[] _buffer = new byte[1 << 20];
    bool _threadsStale = true;

    public double LastRefreshMs { get; private set; }
    public double LastReadMs { get; private set; }

    public void Refresh()
    {
        lock (_lock)
        {
            var clock = Stopwatch.StartNew();
            int needed;
            while (true)
            {
                fixed (byte* p = _buffer)
                {
                    int status = NtQuerySystemInformation(5, p, _buffer.Length, out needed);
                    if (status == 0) break;
                    if (status != unchecked((int)0xC0000004)) return;
                }
                _buffer = new byte[needed + (needed >> 2)];
            }
            var now = _read = DateTime.Now;
            QueryInterruptTimePrecise(out _readTicks);
            LastReadMs = clock.Elapsed.TotalMilliseconds;
            _threadsStale = true;
            fixed (byte* start = _buffer)
            {
                byte* p = start;
                while (true)
                {
                    int pid = (int)*(long*)(p + 80);
                    long created = *(long*)(p + 32);
                    var key = (pid, created);
                    if (!_all.ContainsKey(key))
                    {
                        string exe = *(char**)(p + 64) == null ? "System" : new string(*(char**)(p + 64), 0, *(ushort*)(p + 56) / 2);
                        var facts = Describe(pid, (int)*(long*)(p + 88), created, exe);
                        _all[key] = facts;
                        _latest[pid] = facts;
                    }
                    _lastSeen[key] = now;
                    uint next = *(uint*)p;
                    if (next == 0) break;
                    p += next;
                }
            }
            foreach (var old in _lastSeen.Where(s => now - s.Value > Keep).Select(s => s.Key).ToList())
            {
                if (_latest.TryGetValue(old.Pid, out var l) && ReferenceEquals(l, _all[old])) _latest.Remove(old.Pid);
                _all.Remove(old);
                _lastSeen.Remove(old);
            }
            LastRefreshMs = clock.Elapsed.TotalMilliseconds;
        }
    }

    static readonly HashSet<string> NeverAsk = new(StringComparer.OrdinalIgnoreCase) { "csrss.exe", "dwm.exe", "winlogon.exe", "fontdrvhost.exe",
        // They wake up for every sound, whoever asked for it.
        "taskhostw.exe", "audiodg.exe", "NahimicSvc32.exe", "NahimicSvc64.exe", "RtkAudUService64.exe" };

    /// <summary>
    /// What every program of this user did around a moment. Windows notes for each waiting thread in which clock tick its
    /// wait began. Uses the last reading, so call Refresh first.
    /// </summary>
    /// <param name="moment">Null for an ordinary look: all waits of the last ten ticks, and new threads of a like stretch.</param>
    public Dictionary<int, Trace> Traces(DateTime? moment)
    {
        lock (_lock)
        {
            long now = _read.ToFileTime(), at = (moment ?? _read.AddMilliseconds(-60)).ToFileTime();
            long tick = moment == null ? (long)Math.Floor(_readTicks / TickLength) : (long)Math.Floor((_readTicks - (double)(now - at)) / TickLength);
            int low = moment == null ? -9 : -4, high = moment == null ? 1 : 3;
            long readTick = (long)Math.Floor(_readTicks / TickLength);
            long madeLow = at - 90_000, madeHigh = at + 20_000;
            var result = new Dictionary<int, Trace>();
            int me = Environment.ProcessId, session = -1;
            fixed (byte* start = _buffer)
            {
                for (byte* p = start; session < 0; p += *(uint*)p)
                {
                    if ((int)*(long*)(p + 80) == me) session = *(int*)(p + 100);
                    if (*(uint*)p == 0) break;
                }
                for (byte* p = start; ; p += *(uint*)p)
                {
                    int pid = (int)*(long*)(p + 80);
                    if (pid != me && *(int*)(p + 100) == session && !(_latest.TryGetValue(pid, out var f) && NeverAsk.Contains(f.Exe)))
                    {
                        List<(int, int, int)>? ran = null;
                        int made = 0;
                        for (uint i = 0, n = *(uint*)(p + 4); i < n; i++)
                        {
                            byte* t = p + 256 + i * 80;
                            long off = *(uint*)(t + 24) - (tick & 0xFFFFFFFF);
                            if (off >= low && off <= high) (ran ??= []).Add(((int)*(long*)(t + 48), (int)off, (int)Math.Max(0, readTick - tick - off)));
                            long created = *(long*)(t + 16);
                            if (created >= madeLow && created <= madeHigh) made++;
                        }
                        result[pid] = new(ran ?? (IReadOnlyList<(int, int, int)>)[], made);
                    }
                    if (*(uint*)p == 0) break;
                }
            }
            return result;
        }
    }

    const double TickLength = 156250;
    DateTime _read;
    ulong _readTicks;

    /// <summary>
    /// A program that plays a sound by itself has the sound part of Windows loaded. True as well when that cannot be read.
    /// </summary>
    /// <remarks>Browsers and the like do their sound in one process and the rest in others, so it counts for the whole program.</remarks>
    public bool HasSound(int pid)
    {
        lock (_lock)
        {
            if (!_latest.TryGetValue(pid, out var f)) return true;
            string key = f.Path ?? f.Exe;
            if (_sound.TryGetValue(key, out var known) && DateTime.Now - known.At < TimeSpan.FromMinutes(5)) return known.Has;
            bool has = _latest.Values.Where(p => p.Pid != Environment.ProcessId && (p.Path ?? p.Exe) == key).Any(p => CanPlay(p.Pid));
            _sound[key] = (has, DateTime.Now);
            return has;
        }
    }

    readonly Dictionary<string, (bool Has, DateTime At)> _sound = [];

    public static bool CanPlay(int pid)
    {
        nint h = OpenProcess(0x410, false, pid);
        if (h == 0) return true;
        try
        {
            var modules = new nint[1024];
            fixed (nint* m = modules)
                if (!K32EnumProcessModulesEx(h, m, modules.Length * sizeof(nint), out int bytes, 3)) return true;
                else
                {
                    char* name = stackalloc char[64];
                    for (int i = 0; i < Math.Min(modules.Length, bytes / sizeof(nint)); i++)
                        if (new string(name, 0, K32GetModuleBaseName(h, m[i], name, 64)).Equals("AudioSes.dll", StringComparison.OrdinalIgnoreCase)) return true;
                    return false;
                }
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernelbase")] static extern void QueryInterruptTimePrecise(out ulong ticks);
    [DllImport("kernel32")] static extern bool K32EnumProcessModulesEx(nint process, nint* modules, int size, out int needed, int which);
    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "K32GetModuleBaseNameW")] static extern int K32GetModuleBaseName(nint process, nint module, char* name, int size);

    /// <summary>For the probe: when each thread of a program began and began to wait, in ms relative to a moment.</summary>
    public string Threads(int wanted, DateTime moment)
    {
        lock (_lock)
        {
            fixed (byte* start = _buffer)
                for (byte* p = start; ; p += *(uint*)p)
                {
                    if ((int)*(long*)(p + 80) == wanted)
                        return string.Join("  ", Enumerable.Range(0, *(int*)(p + 4)).Select(i => Line((nint)p + 256 + i * 80)));
                    if (*(uint*)p == 0) return "gone";
                }
        }
        string Line(nint a)
        {
            byte* t = (byte*)a;
            return $"[made {Math.Max(-99999, (DateTime.FromFileTime(*(long*)(t + 16)) - moment).TotalMilliseconds):0} wait {*(uint*)(t + 24) * 15.625 - (Environment.TickCount64 - (DateTime.Now - moment).TotalMilliseconds):0} state {*(int*)(t + 68)}]";
        }
    }

    /// <summary>When the first thread began in a program of this name since a moment, or null.</summary>
    public DateTime? FirstThread(string exe, DateTime since)
    {
        lock (_lock)
        {
            long low = since.ToFileTime(), first = long.MaxValue;
            fixed (byte* start = _buffer)
                for (byte* p = start; ; p += *(uint*)p)
                {
                    if (_latest.TryGetValue((int)*(long*)(p + 80), out var f) && f.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase))
                        for (uint i = 0, n = *(uint*)(p + 4); i < n; i++)
                        {
                            long made = *(long*)(p + 256 + i * 80 + 16);
                            if (made >= low) first = Math.Min(first, made);
                        }
                    if (*(uint*)p == 0) break;
                }
            return first == long.MaxValue ? null : DateTime.FromFileTime(first);
        }
    }

    /// <summary>Parts of Windows that take part in every sound and never want one themselves.</summary>
    public bool IsPartOfSound(ProcessFacts p) => NeverAsk.Contains(p.Exe);

    public ProcessFacts? Find(int pid)
    {
        if (pid <= 0) return null;
        lock (_lock)
        {
            // A known number can belong to a new process by now, so the start time is compared.
            if (_latest.TryGetValue(pid, out var known) && (CreatedOf(pid) is not { } c || c == known.Started)) return known;
            Refresh();
            return _latest.GetValueOrDefault(pid);
        }
    }

    public int ProcessOfThread(int thread)
    {
        lock (_lock)
        {
            if (_threadsStale) ReadThreads();
            if (_threads.TryGetValue(thread, out int pid)) return pid;
            Refresh();
            ReadThreads();
            return _threads.GetValueOrDefault(thread);
        }
    }

    /// <summary>Rarely needed, so the thread list of the last reading is only gone through on demand.</summary>
    void ReadThreads()
    {
        _threads.Clear();
        _threadsStale = false;
        fixed (byte* start = _buffer)
            for (byte* p = start; ; p += *(uint*)p)
            {
                uint threads = *(uint*)(p + 4);
                for (uint i = 0; i < threads; i++) _threads[(int)*(long*)(p + 256 + i * 80 + 48)] = (int)*(long*)(p + 80);
                if (*(uint*)p == 0) break;
            }
    }

    /// <summary>The process that started this one, or null when it is unknown or its number was reused.</summary>
    public ProcessFacts? ParentOf(ProcessFacts p)
    {
        lock (_lock)
            return _all.Values.Where(x => x.Pid == p.ParentPid && x.Pid != 0 && x.Started <= p.Started).MaxBy(x => x.Started);
    }

    public List<ProcessFacts> StartedBetween(DateTime from, DateTime to)
    {
        lock (_lock) return _all.Values.Where(p => p.Started >= from && p.Started <= to).OrderBy(p => p.Started).ToList();
    }

    /// <summary>What a program calls itself, otherwise the name of its file.</summary>
    public static string NameOf(string path)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(v.FileDescription)) return v.FileDescription.Trim();
            if (!string.IsNullOrWhiteSpace(v.ProductName)) return v.ProductName.Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return System.IO.Path.GetFileNameWithoutExtension(path);
    }

    static ProcessFacts Describe(int pid, int parent, long created, string exe)
    {
        string? path = null, command = null;
        nint h = pid > 4 ? OpenProcess(0x1000, false, pid) : 0;
        if (h != 0)
        {
            char* buf = stackalloc char[1024];
            int len = 1024;
            if (QueryFullProcessImageName(h, 0, buf, ref len)) path = new string(buf, 0, len);
            command = CommandLine(h);
            CloseHandle(h);
        }
        return new(pid, parent, created > 0 ? DateTime.FromFileTime(created) : DateTime.MinValue, exe, path, command, path != null ? NameOf(path) : System.IO.Path.GetFileNameWithoutExtension(exe));
    }

    static string? CommandLine(nint h)
    {
        NtQueryInformationProcess(h, 60, null, 0, out int size);
        if (size is <= 0 or > 1 << 17) return null;
        var data = new byte[size];
        fixed (byte* p = data)
        {
            if (NtQueryInformationProcess(h, 60, p, size, out _) != 0) return null;
            return new string(*(char**)(p + 8), 0, *(ushort*)p / 2);
        }
    }

    static DateTime? CreatedOf(int pid)
    {
        nint h = OpenProcess(0x1000, false, pid);
        if (h == 0) return null;
        bool ok = GetProcessTimes(h, out long created, out _, out _, out _);
        CloseHandle(h);
        return ok ? DateTime.FromFileTime(created) : null;
    }

    [DllImport("ntdll")] static extern int NtQuerySystemInformation(int kind, byte* data, int size, out int needed);
    [DllImport("ntdll")] static extern int NtQueryInformationProcess(nint h, int kind, byte* data, int size, out int needed);
    [DllImport("kernel32")] static extern nint OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32")] static extern bool GetProcessTimes(nint h, out long created, out long exit, out long kernel, out long user);
    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")] static extern bool QueryFullProcessImageName(nint h, int flags, char* name, ref int size);
}
