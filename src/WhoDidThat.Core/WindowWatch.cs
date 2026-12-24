using System.Runtime.InteropServices;

namespace WhoDidThat.Core;

/// <summary>Follows top-level windows through Windows' own event messages. Nothing is loaded into other programs.</summary>
public sealed unsafe class WindowWatch(ProcessTable processes, ChoiceWatch choice, Action<Happening> report, Action<nint, ProcessFacts> named, Blocks? blocks = null)
{
    sealed class Seen
    {
        public ProcessFacts? Who;
        public string Class = "", Title = "";
        public int Width, Height, Style, ExStyle;
        public DateTime Shown;
        public bool Visible, Uninvited, After, InUse, Corner, Part;
        public int Clicked;
        public ProcessFacts? Client;
        public DateTime AskUntil;
    }

    static readonly HashSet<string> Ignored = ["#32768", "tooltips_class32", "IME", "MSCTFIME UI", "SysShadow", "ForegroundStaging",
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "XamlExplorerHostIslandWindow", "TaskListThumbnailWnd", "MultitaskingViewFrame", "Progman", "WorkerW"];

    readonly Dictionary<nint, Seen> _windows = [];
    WinEventProc? _callback;
    nint _front, _earlier;
    ProcessFacts? _frontWho, _earlierWho;
    DateTime _frontGone;
    int _lost;

    /// <summary>Windows that were gone before anything about them could be read.</summary>
    public int Lost => _lost;

    /// <summary>Must be called on a thread that then runs a message loop.</summary>
    public void Start()
    {
        _callback = OnEvent;
        _front = GetForegroundWindow();
        if (_front != 0) _frontWho = Read(_front, 0)?.Who;
        foreach (var (a, b) in new[] { (0x3u, 0x3u), (0x16u, 0x17u), (0x8000u, 0x8003u), (0x8017u, 0x8018u) })
            if (SetWinEventHook(a, b, 0, _callback, 0, 0, 0) == 0) throw new InvalidOperationException("SetWinEventHook failed");
    }

    void OnEvent(nint hook, uint ev, nint hwnd, int obj, int child, uint thread, uint time)
    {
        if (obj != 0 || child != 0 || hwnd == 0) return;
        var at = DateTime.Now - TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - time));
        switch (ev)
        {
            case 0x8000: Read(hwnd, thread); break;
            case 0x8002 or 0x8018: OnShow(hwnd, thread, at); break;
            case 0x8003 or 0x8017 or 0x8001:
                OnHide(hwnd, at);
                if (ev == 0x8001) _windows.Remove(hwnd);
                break;
            case 0x16: if (hwnd == _front) _frontGone = at; break;
            case 0x3: OnFront(hwnd, thread, at); break;
        }
    }

    Seen? Read(nint hwnd, uint thread)
    {
        _windows.TryGetValue(hwnd, out var seen);
        if (IsWindow(hwnd))
        {
            if (GetAncestor(hwnd, 2) != hwnd) return null;
            GetWindowThreadProcessId(hwnd, out int pid);
            seen ??= new();
            if (pid != 0 && seen.Who?.Pid != pid) seen.Who = processes.Find(pid) ?? seen.Who;
            char* text = stackalloc char[256];
            seen.Class = new string(text, 0, GetClassName(hwnd, text, 256));
            // InternalGetWindowText never waits for the other program.
            int n = InternalGetWindowText(hwnd, text, 256);
            if (n > 0) seen.Title = new string(text, 0, n);
            if (GetWindowRect(hwnd, out var r)) (seen.Width, seen.Height) = (r.Right - r.Left, r.Bottom - r.Top);
            seen.Style = GetWindowLong(hwnd, -16);
            seen.ExStyle = GetWindowLong(hwnd, -20);
            _windows[hwnd] = seen;
            AskConsole(seen);
        }
        else if (seen == null)
        {
            // Already gone. The thread that made it may still lead to its program.
            int pid = processes.ProcessOfThread((int)thread);
            if (pid == 0) return null;
            _windows[hwnd] = seen = new() { Who = processes.Find(pid) };
        }
        return seen;
    }

    /// <summary>
    /// A black window is drawn by Windows Terminal, which Windows starts by itself. The program inside has a hidden
    /// console window of its own that belongs to the Terminal window, and that names it for certain. Until then the
    /// parent of the conhost.exe that began just before is the best guess.
    /// </summary>
    (ProcessFacts? Who, bool Sure) Behind(Seen s)
    {
        if (s.Who is not { } w || !w.Exe.Equals("WindowsTerminal.exe", StringComparison.OrdinalIgnoreCase)
            || w.Command?.Contains("-Embedding", StringComparison.OrdinalIgnoreCase) != true) return (s.Who, true);
        if (s.Client != null) return (s.Client, true);
        var near = processes.StartedBetween(w.Started.AddSeconds(-3), w.Started.AddMilliseconds(500))
            .Where(p => p.Exe.Equals("conhost.exe", StringComparison.OrdinalIgnoreCase))
            .Select(processes.ParentOf).OfType<ProcessFacts>()
            .Where(p => p.Pid != Environment.ProcessId).Distinct().ToList();
        var named = near.Where(p => p.Path != null && s.Title.Contains(p.Path, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count > 0) return (named[^1], false);
        // The console was asked for just before its window; what began after that is another program's.
        var before = near.Where(p => p.Started <= w.Started).ToList();
        return near.Count == 0 ? (w, false) : (before.Count > 0 ? before[^1] : near[0], false);
    }

    static bool IsConsoleHost(Seen s) => s.Class == "CASCADIA_HOSTING_WINDOW_CLASS";

    /// <summary>Called every few milliseconds while a black window is still without its program.</summary>
    /// <returns>False when nothing is left to look for.</returns>
    public bool Tick()
    {
        bool more = false;
        foreach (var (hwnd, s) in _windows)
        {
            if (s.AskUntil == default) continue;
            nint inner = 0;
            while ((inner = FindWindowEx(0, inner, "PseudoConsoleWindow", null)) != 0)
            {
                if (GetWindow(inner, 4) != hwnd) continue;
                GetWindowThreadProcessId(inner, out int pid);
                if (processes.Find(pid) is not { } client) continue;
                // For the first moments the window still belongs to the console itself; the program takes it over.
                if (client.Exe.ToLowerInvariant() is "openconsole.exe" or "conhost.exe") continue;
                s.Client = client;
                named(hwnd, client);
                Block(hwnd, s);
                break;
            }
            if (s.Client != null || DateTime.Now > s.AskUntil) s.AskUntil = default;
            else more = true;
        }
        return more;
    }

    void AskConsole(Seen s)
    {
        if (!IsConsoleHost(s) || s.Client != null || s.AskUntil != default) return;
        s.AskUntil = DateTime.Now.AddSeconds(2);
        SetTimer(0, 0, 15, 0);
    }

    void Report(DateTime at, Kind kind, Seen s, nint hwnd, double seconds = 0, bool after = false)
    {
        var (who, sure) = Behind(s);
        report(new(at, kind, who, Label(s), seconds) {Window = hwnd, Title = s.Title, Class = s.Class, Width = s.Width, Height = s.Height, Sure = sure, Uninvited = s.Uninvited, InUse = s.InUse, Corner = s.Corner, AfterChoice = after || s.After && kind is not (Kind.FocusTaken or Kind.FocusFellBack) });
    }

    /// <summary>A menu, a tooltip or a small card that the program in front shows beside its own window. It has no title.</summary>
    bool IsPart(Seen s, nint front) => s.Title.Length == 0 && s.Who?.Path != null && _windows.TryGetValue(front, out var f) && f.Who?.Path == s.Who.Path;

    /// <summary>Dialogs, menus and tooltips look different: they have a title bar, belong to another window or are smaller.</summary>
    static bool IsInCorner(nint hwnd, Seen s)
    {
        if ((s.ExStyle & 8) == 0 || (s.Style & 0xC00000) == 0xC00000 || GetWindow(hwnd, 4) is not 0 and var owner && IsWindowVisible(owner) || s.Width < 160 || s.Height < 80 || !GetWindowRect(hwnd, out var r)) return false;
        var m = new Monitor { Size = sizeof(Monitor) };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref m)) return false;
        var w = m.Work;
        int wide = w.Right - w.Left, high = w.Bottom - w.Top, near = high / 16;
        return s.Width < wide / 2 && s.Height < high * 2 / 3
            && (Math.Abs(r.Left - w.Left) <= near || Math.Abs(w.Right - r.Right) <= near) && (Math.Abs(r.Top - w.Top) <= near || Math.Abs(w.Bottom - r.Bottom) <= near);
    }

    struct Monitor { public int Size; public Rect All, Work; public uint Flags; }

    /// <summary>Shows the notifications and the volume; those are told as notifications.</summary>
    static bool IsShell(Seen s) => s.Who?.Exe.Equals("ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase) == true;

    static bool Matters(Seen s) =>
        !s.Part && !IsShell(s) && s.Who?.Pid != Environment.ProcessId && !Ignored.Contains(s.Class) &&
        (s.Style & 0x40000000) == 0 && s.Width >= 60 && s.Height >= 30 &&
        !((s.ExStyle & 0x80) != 0 && (s.ExStyle & 0x20) != 0); // see-through overlays

    void OnShow(nint hwnd, uint thread, DateTime at)
    {
        var s = Read(hwnd, thread);
        if (s == null) { if (!IsWindow(hwnd)) _lost++; return; }
        if (s.Visible || IsWindow(hwnd) && IsCloaked(hwnd)) return;
        s.Visible = true;
        s.Shown = at;
        var (since, clicked) = choice.Before(at);
        s.Corner = since > TimeSpan.FromSeconds(1.5) && IsInCorner(hwnd, s);
        s.Part = !s.Corner && IsPart(s, _front);
        s.Clicked = clicked;
        // A click in one program does not ask another one for a window. Shortly after it nobody can be sure, so that is said.
        bool stranger = since < TimeSpan.FromSeconds(1.5) && IsStranger(Behind(s).Who, clicked);
        s.Uninvited = since > TimeSpan.FromSeconds(1.5) || stranger && since > FocusJudge.Moment;
        s.After = stranger && !s.Uninvited;
        s.InUse = false;
        if (s.Uninvited || s.After)
        {
            var by = Behind(s).Who;
            // What the user has just opened may take its time. A second window of it is worth a word, the first is not.
            if (OpenedByUser(by)) (s.Uninvited, s.After, s.InUse) = (false, false, HasWindow(s));
            else if (s.Uninvited && IsWorkingIn(by, hwnd)) (s.Uninvited, s.InUse) = (false, true);
        }
        if (!Matters(s)) return;
        // Windows Terminal shows its window a second time when it is ready.
        if (!IsConsoleHost(s) || s.Client != null) Block(hwnd, s);
        Report(at, Kind.WindowOpened, s, hwnd);
    }

    /// <summary>Never a window the user has just asked for, whatever is blocked.</summary>
    void Block(nint hwnd, Seen s)
    {
        if (blocks?.AnyWindow != true || (s.Client ?? s.Who) is not { } who || !s.Uninvited && !s.InUse && !IsStranger(who, s.Clicked) || StartedByUser(who) && !HasWindow(s)) return;
        blocks.Take(hwnd, who.Path, s.Class, s.Title, s.Width, s.Height, () => Answers.Behind(who, processes), who.Command);
    }

    /// <summary>Opened from the desktop, the taskbar or the Start menu a moment ago; slow programs show their window late.</summary>
    bool StartedByUser(ProcessFacts w) =>
        DateTime.Now - w.Started < TimeSpan.FromSeconds(30) && processes.ParentOf(w)?.Exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Another window of the same program is open already, so this is not the one the user is waiting for.</summary>
    bool HasWindow(Seen s) => _windows.Values.Any(x => x != s && x.Visible && x.Title.Length > 0 && x.Who != null && x.Who.Pid == s.Who?.Pid);

    static readonly HashSet<string> Shell = new(StringComparer.OrdinalIgnoreCase) { "explorer.exe", "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe", "ShellExperienceHost.exe" };

    /// <summary>
    /// The user clicked or pressed a key in the desktop, the taskbar or the Start menu, and this program, or the one that started it,
    /// began right after. Or it began after the question of Windows for permission, whose buttons nobody else can see.
    /// </summary>
    bool OpenedByUser(ProcessFacts? who)
    {
        for (int i = 0; who != null && i < 4 && DateTime.Now - who.Started < TimeSpan.FromSeconds(30); i++)
        {
            var parent = processes.ParentOf(who);
            var (since, where) = choice.Before(who.Started);
            bool desktop = parent?.Exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) == true;
            // Apps from the Store are started by a service of Windows.
            bool service = parent != null && parent.Exe.ToLowerInvariant() is "svchost.exe" or "sihost.exe" && parent?.Command?.Contains("Schedule", StringComparison.OrdinalIgnoreCase) != true;
            if (since < TimeSpan.FromSeconds(2) && (desktop || service && processes.Find(where) is { } at && Shell.Contains(at.Exe))) return true;
            if (desktop && processes.StartedBetween(who.Started.AddSeconds(-60), who.Started).Any(p => p.Exe.Equals("consent.exe", StringComparison.OrdinalIgnoreCase))) return true;
            who = parent;
        }
        return false;
    }

    /// <summary>
    /// The user is active, and in front is this very program, one from its folder or the one that started it. A window can be the
    /// answer to a click of some seconds ago, such as the first "Print", and then nobody may say that it came by itself.
    /// </summary>
    bool IsWorkingIn(ProcessFacts? who, nint window)
    {
        var (at, front) = window == _front ? (_earlier, _earlierWho) : (_front, _frontWho);
        if (who == null || front == null || choice.SinceInput() > TimeSpan.FromSeconds(10)) return false;
        if (who.Pid == front.Pid) return true;
        // The window in front was closed, and nothing has taken its place yet.
        if (!IsWindowVisible(at)) return false;
        if ( who.Path != null && who.Path.Equals(front.Path, StringComparison.OrdinalIgnoreCase)) return true;
        if (Shell.Contains(front.Exe)) return false;
        if (who.Path != null && front.Path != null && Path.GetDirectoryName(who.Path) is { } folder && folder.Equals(Path.GetDirectoryName(front.Path), StringComparison.OrdinalIgnoreCase)
            && !folder.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) return true;
        return IsFrom(who, front);
    }

    void OnHide(nint hwnd, DateTime at)
    {
        if (hwnd == _front) _frontGone = at;
        if (!_windows.TryGetValue(hwnd, out var s) || !s.Visible) return;
        if (IsWindow(hwnd)) Read(hwnd, 0);
        s.Visible = false;
        double stayed = (at - s.Shown).TotalSeconds;
        if (Matters(s) && stayed < 5) Report(at, Kind.WindowVanished, s, hwnd, stayed);
    }

    void OnFront(nint hwnd, uint thread, DateTime at)
    {
        nint before = _front;
        var whoBefore = _frontWho;
        if (before != hwnd) (_earlier, _earlierWho) = (before, whoBefore);
        _front = hwnd;
        var s = Read(hwnd, thread);
        _frontWho = s?.Who;
        if (s == null || before == hwnd || Ignored.Contains(s.Class) || s.Who?.Pid == Environment.ProcessId || IsShell(s) || IsPart(s, before)) return;
        var (since, clicked) = choice.Before(at);
        var closed = at - _frontGone;
        bool gone = before == 0 || !IsWindow(before) || !IsWindowVisible(before) || IsIconic(before) || at - _frontGone < TimeSpan.FromMilliseconds(400);
        _frontGone = default;
        // Windows falls back to a window that was there already, never to a new one, unless a program goes on with its next window.
        if (gone && (!s.Visible || at - s.Shown < TimeSpan.FromSeconds(1)) && (whoBefore == null || closed > TimeSpan.FromSeconds(1.5) || !Belong(s.Who, whoBefore))) gone = false;
        var by = Behind(s).Who;
        bool opened = OpenedByUser(by) || since >= FocusJudge.Moment && IsWorkingIn(by, hwnd);
        var kind = FocusJudge.Judge(since, gone, opened);
        Report(at, kind, s, hwnd, after: kind == Kind.FocusByUser && !gone && !opened && IsStranger(s.Who, clicked));
    }

    /// <summary>The user clicked in one program and another one, with no tie between them, came forward.</summary>
    bool IsStranger(ProcessFacts? who, int where)
    {
        var clicked = processes.Find(where);
        if (who == null || clicked == null || clicked.Exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) || clicked.Exe.EndsWith("Host.exe", StringComparison.OrdinalIgnoreCase)) return false;
        return !Belong(clicked, who);
    }

    /// <summary>The same program, one that started the other, or two from the same folder.</summary>
    bool Belong(ProcessFacts? a, ProcessFacts? b)
    {
        if (a == null || b == null) return true;
        return a.Pid == b.Pid || a.Path != null && b.Path != null && Path.GetDirectoryName(a.Path) == Path.GetDirectoryName(b.Path) || IsFrom(a, b) || IsFrom(b, a);
    }

    /// <summary>The second one started the first, directly or through others.</summary>
    bool IsFrom(ProcessFacts? child, ProcessFacts parent)
    {
        for (int i = 0; child != null && i < 20; i++, child = processes.ParentOf(child)) if (child.Pid == parent.Pid) return true;
        return false;
    }

    static string Label(Seen s) => $"\"{s.Title}\" [{s.Class}] {s.Width}x{s.Height}";

    static bool IsCloaked(nint hwnd) => DwmGetWindowAttribute(hwnd, 14, out int c, 4) == 0 && c != 0;

    delegate void WinEventProc(nint hook, uint ev, nint hwnd, int obj, int child, uint thread, uint time);
    struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32")] static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern bool IsWindow(nint h);
    [DllImport("user32")] static extern nint GetWindow(nint h, uint which);
    [DllImport("user32")] static extern nint SetTimer(nint h, nint id, uint ms, nint proc);
    [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "FindWindowExW")] static extern nint FindWindowEx(nint parent, nint after, string cls, string? title);
    [DllImport("user32")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] static extern bool IsIconic(nint h);
    [DllImport("user32")] static extern nint MonitorFromWindow(nint h, uint otherwise);
    [DllImport("user32", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(nint monitor, ref Monitor m);
    [DllImport("user32")] static extern nint GetAncestor(nint h, uint flag);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")] static extern int GetClassName(nint h, char* s, int n);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int InternalGetWindowText(nint h, char* s, int n);
    [DllImport("user32")] static extern bool GetWindowRect(nint h, out Rect r);
    [DllImport("user32", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(nint h, int i);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint h, int a, out int v, int size);
}
