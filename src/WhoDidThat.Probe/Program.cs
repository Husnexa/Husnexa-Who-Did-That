using System.Text.Json;
using System.Diagnostics;
using Trace = WhoDidThat.Core.Trace;
using System.Runtime.InteropServices;
using WhoDidThat.Core;

Console.OutputEncoding = System.Text.Encoding.UTF8;
return args.FirstOrDefault() switch
{
    "listen" => Listen(int.Parse(args.ElementAtOrDefault(1) ?? "30")),
    "act" => Acts.Do(args[1], args.ElementAtOrDefault(2) ?? ""),
    "cost" => Cost(),
    "timing" => Timing(),
    "taps" => Taps(),
    "calls" => Calls(args[1], int.Parse(args[2]), int.Parse(args[3])),
    "exact" => Exact.Run(args.ElementAtOrDefault(1)),
    ExactNames.Argument => Exact.Listen(args[1]),
    "ting" => Ting.Run(args.ElementAtOrDefault(1)),
    "trial" => new Trial().Run(args.ElementAtOrDefault(1)),
    _ => Usage(),
};

// Judges a recorded file: calls <file> <pid of the player> <pid of the sound service>
static int Calls(string file, int player, int service)
{
    var judge = new AskerJudge((pid, time, asked) => Console.WriteLine($"{DateTime.FromFileTime(time):HH:mm:ss.fff}  {pid}  {(asked ? "asked the player" : "began to play itself")}")) { Player = player, SoundService = service };
    using var trace = new CallTrace(judge, file);
    trace.Run();
    return 0;
}

static int Usage() { Console.WriteLine("listen [seconds] | trial [sound | console | windows | choice | logic | block] | ting"); return 1; }

// When the sender last ran and began threads, compared with Windows' player and the sound engine.
static int Timing()
{
    using var w = new Watcher();
    int sender = 0;
    w.Happened += h =>
    {
        if (h.Kind != Kind.SystemSound) return;
        var since = h.Time.AddMilliseconds(-300);
        double Off(DateTime? t) => t == null ? double.NaN : (t.Value - h.Time).TotalMilliseconds;
        Console.WriteLine($"  player {Off(w.Processes.FirstThread("taskhostw.exe", since)):0} engine {Off(w.Processes.FirstThread("audiodg.exe", since)):0} sender " +
            string.Join(" ", w.Processes.Threads(sender, h.Time).Split("  ").Where(t => System.Text.RegularExpressions.Regex.Matches(t, @"-?\d+").Take(2).Any(m => int.Parse(m.Value) is > -160 and < 30))));
    };
    w.Start();
    Thread.Sleep(500);
    foreach (string way in new[] { "beep" })
    {
        using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"act many {way}") { CreateNoWindow = true })!;
        sender = p.Id;
        Console.WriteLine(way);
        p.WaitForExit(25000);
    }
    return 0;
}

// The shortest clicks there are, on this program's own window, which opens under the mouse. The mouse is not moved.
static int Taps()
{
    using var w = new Watcher();
    w.Start();
    int seen = 0, sent = 0;
    var f = Acts.Make("Probe taps");
    f.StartPosition = FormStartPosition.Manual;
    f.TopMost = true;
    f.Location = new(Cursor.Position.X - 160, Cursor.Position.Y - 90);
    f.Shown += async (_, _) =>
    {
        await Task.Delay(900);
        for (int i = 0; i < 40; i++)
        {
            if (!Acts.IsUnderMouse(f.Handle)) break;
            Acts.Click();
            sent++;
            await Task.Delay(60);
            if (w.Choice.Since < TimeSpan.FromMilliseconds(100)) seen++;
            await Task.Delay(100);
        }
        f.Close();
    };
    Application.Run(f);
    Console.WriteLine($"shortest clicks noticed: {seen} of {sent}");
    return seen == sent && sent > 0 ? 0 : 1;
}

// Which thread of the watcher uses the processor.
static int Cost()
{
    using var w = new Watcher();
    var ids = new HashSet<int>(Process.GetCurrentProcess().Threads.Cast<ProcessThread>().Select(t => t.Id));
    w.Start();
    Thread.Sleep(3000);
    var before = Process.GetCurrentProcess().Threads.Cast<ProcessThread>().ToDictionary(t => t.Id, t => t.TotalProcessorTime.TotalMilliseconds);
    Thread.Sleep(20000);
    foreach (var t in Process.GetCurrentProcess().Threads.Cast<ProcessThread>().OrderBy(t => t.StartTime))
        if (t.TotalProcessorTime.TotalMilliseconds - before.GetValueOrDefault(t.Id) is > 1 and var ms)
            Console.WriteLine($"thread {t.Id} {(ids.Contains(t.Id) ? "old" : "new")}: {ms / 200:0.00}% of one core");
    Console.WriteLine($"process list {w.Processes.LastReadMs:0.0} ms, {w.Processes.LastRefreshMs:0.0} ms in all");
    return 0;
}

static int Listen(int seconds)
{
    using var w = new Watcher();
    w.Happened += h => Console.WriteLine(Show(w, h));
    w.Start();
    var cpu = Process.GetCurrentProcess().TotalProcessorTime;
    var from = DateTime.Now;
    Thread.Sleep(seconds * 1000);
    var me = Process.GetCurrentProcess();
    Console.WriteLine($"cpu {(me.TotalProcessorTime - cpu).TotalMilliseconds / (seconds * 10.0):0.00}% of one core, memory {me.WorkingSet64 >> 20} MB, process list {w.Processes.LastReadMs:0.0} + {w.Processes.LastRefreshMs - w.Processes.LastReadMs:0.0} ms, windows lost {w.Windows.Lost}, sound error: {w.Sounds.Error ?? "none"}");
    var toasts = NotificationLog.Since(from, out var error);
    foreach (var t in toasts) Console.WriteLine($"{t.Time:HH:mm:ss.fff} Notification from {NotificationLog.NameOf(t.App)} {t.Site}");
    if (error != null) Console.WriteLine("notifications: " + error);
    return 0;
}

static string Show(Watcher w, Happening h)
{
    var parent = h.Who == null ? null : w.Processes.ParentOf(h.Who);
    return $"{h.Time:HH:mm:ss.fff} {h.Kind,-14} {h.Who?.Name ?? "?"} ({h.Who?.Exe}) from {parent?.Exe ?? "?"} {h.Detail} {(h.Seconds > 0 ? $"{h.Seconds * 1000:0} ms" : "")}";
}

/// <summary>Small deeds done by a separate process, so the watcher has something real to name.</summary>
static class Acts
{
    public static int Do(string what, string arg)
    {
        switch (what)
        {
            case "window":
                var f = Make("Probe window");
                f.Shown += async (_, _) => { await Task.Delay(int.Parse(arg)); f.Close(); };
                Application.Run(f);
                break;
            case "steal":
                var s = Make("Probe thief");
                s.Shown += async (_, _) => { ComeForward(s.Handle); await Task.Delay(1200); s.Close(); };
                Application.Run(s);
                break;
            case "tone": PlaySound(Tone(int.Parse(arg)), 0, 0x4 | 0x2); break;
            case "choose":
                // Tab is pressed only while this program's own window is in front, then a second window opens.
                var c = Make("Probe first");
                c.Shown += async (_, _) =>
                {
                    ComeForward(c.Handle);
                    await Task.Delay(1000);
                    if (GetForegroundWindow() == c.Handle) { Press(0x09); Make("Probe chosen").Show(); }
                    await Task.Delay(800);
                    c.Close();
                };
                Application.Run(c);
                break;
            case "askedcorner":
            case "asked": // tells when, then opens a second window or takes the front, like a program that was clicked
                var first = Make("Probe first");
                first.Shown += async (_, _) =>
                {
                    await Task.Delay(400);
                    Console.WriteLine("now");
                    await Task.Delay(int.Parse(arg));
                    if (what == "askedcorner")
                    {
                        var free = Screen.PrimaryScreen!.WorkingArea;
                        new Quiet { Text = "Win a prize", Width = 300, Height = 160, TopMost = true, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new(free.Right - 320, free.Bottom - 180) }.Show();
                    }
                    else Make("Probe chosen").Show();
                    await Task.Delay(500);
                    first.Close();
                };
                Application.Run(first);
                break;
            case "opener": // starts another program like the desktop does, and that one shows its window late
                Thread.Sleep(300);
                Console.WriteLine("now");
                Thread.Sleep(100);
                using (Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "late.exe"), $"act late {arg}") { CreateNoWindow = true })) { }
                Thread.Sleep(12000);
                break;
            case "late":
                Thread.Sleep(int.Parse(arg));
                var main = Make("Probe late");
                main.Shown += async (_, _) => { await Task.Delay(1200); Make("Probe offer").Show(); await Task.Delay(700); main.Close(); };
                Application.Run(main);
                break;
            case "crash":
                var broken = new Watcher(new Options { Blocked = [JsonSerializer.Deserialize<WhoDidThat.Core.Block>(File.ReadAllText(arg))!] });
                AppDomain.CurrentDomain.UnhandledException += (_, _) => broken.Dispose();
                broken.Start();
                Thread.Sleep(3500);
                throw new InvalidOperationException("on purpose");
            case "closer": // was in front, and closes just when another program comes
                var front = Make("Probe front");
                front.Shown += async (_, _) => { ComeForward(front.Handle); await Task.Delay(700); Console.WriteLine("now"); await Task.Delay(int.Parse(arg)); front.Close(); };
                Application.Run(front);
                break;
            case "box":
                _ = Task.Run(async () => { await Task.Delay(1200); Environment.Exit(0); });
                MessageBox.Show("Who Did That: test", "Probe box", MessageBoxButtons.OK, MessageBoxIcon.Information);
                break;
            case "shot": // a picture of the app's own window only
                nint target = FindWindow(null, "Who Did That");
                GetWindowRect(target, out var box);
                using (var picture = new Bitmap(box.Right - box.Left, box.Bottom - box.Top))
                {
                    using (var g = Graphics.FromImage(picture)) { nint dc = g.GetHdc(); PrintWindow(target, dc, 2); g.ReleaseHdc(dc); }
                    picture.Save(arg);
                }
                break;
            case "popup":
                var pop = new Quiet { Text = "Win a prize", Width = 300, Height = 160, TopMost = true, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual };
                var area = Screen.PrimaryScreen!.WorkingArea;
                pop.Location = new(area.Right - 320, area.Bottom - 180);
                pop.Shown += async (_, _) => { await Task.Delay(int.Parse(arg)); pop.Close(); };
                Application.Run(pop);
                break;
            case "many":
                for (int i = 0; i < 8; i++) { Thread.Sleep(2500); if (arg == "alias") PlaySystem("SystemAsterisk", 0, 0x10000 | 0x200000); else MessageBeep(0x40); }
                Thread.Sleep(1000);
                break;
            case "ringer":
                Thread.Sleep(int.Parse(Environment.GetCommandLineArgs()[4]));
                foreach (int gap in new[] { 2100, 3300, 2700, 1900 }) { Thread.Sleep(gap); if (arg == "alias") PlaySystem("SystemAsterisk", 0, 0x10000 | 0x200000); else MessageBeep(0x40); }
                Thread.Sleep(1500);
                break;
            case "formringer":
                var rf = Make("Probe ringer");
                var gaps = new Queue<int>([3300, 2700, 1900]);
                var timer = new System.Windows.Forms.Timer { Interval = int.Parse(Environment.GetCommandLineArgs()[4]) + 2100 };
                int rung = 0;
                timer.Tick += (_, _) => { if (rung++ == 4) return; MessageBeep(0x40); if (gaps.TryDequeue(out int g)) timer.Interval = g; else { timer.Interval = 1500; timer.Tick += (_, _) => rf.Close(); } };
                timer.Start();
                Application.Run(rf);
                break;
            case "formbeep":
                var b = Make("Probe beeper");
                b.Shown += async (_, _) => { await Task.Delay(700); MessageBeep(uint.Parse(arg)); await Task.Delay(900); b.Close(); };
                Application.Run(b);
                break;
            case "beeper": // waits long enough to be an ordinary running program, then beeps
                Thread.Sleep(2000);
                if (arg == "alias") PlaySystem("SystemAsterisk", 0, 0x10000 | 0x200000);
                else if (arg == "beep") MessageBeep(0x40);
                Thread.Sleep(1500);
                break;
            case "once": Thread.Sleep(700); PlaySystem("SystemAsterisk", 0, 0x10000 | 0x200000); Thread.Sleep(800); break;
            case "later": Thread.Sleep(400); MessageBeep(0x10); Thread.Sleep(1500); break;
            case "beep": MessageBeep(0x40); Thread.Sleep(1500); break;
        }
        return 0;
    }

    public static Form Make(string title) => new() { Text = title, Width = 320, Height = 140, StartPosition = FormStartPosition.CenterScreen };

    /// <summary>F24 does nothing in programs, but Windows then lets the sender bring a window forward.</summary>
    public static void ComeForward(nint window)
    {
        Press(0x87);
        SetForegroundWindow(window);
    }

    public static void Press(byte key) { keybd_event(key, 0, 0, 0); Thread.Sleep(40); keybd_event(key, 0, 2, 0); }

    /// <summary>Down and up at the same moment, as from a touchpad.</summary>
    public static void Click() { mouse_event(2, 0, 0, 0, 0); mouse_event(4, 0, 0, 0, 0); }
    public static bool IsUnderMouse(nint h) { GetCursorPos(out var p); return GetAncestor(WindowFromPoint(p), 2) == h; }

    static byte[] Tone(int ms)
    {
        int n = 44100 * ms / 1000;
        var m = new MemoryStream();
        var w = new BinaryWriter(m);
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(44100); w.Write(88200); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2);
        for (int i = 0; i < n; i++) w.Write((short)(1500 * Math.Sin(i * 2 * Math.PI * 880 / 44100)));
        return m.ToArray();
    }

    [DllImport("winmm")] static extern bool PlaySound(byte[] data, nint module, uint flags);
    [DllImport("user32")] static extern bool MessageBeep(uint kind);
    [DllImport("winmm", EntryPoint = "PlaySoundW", CharSet = CharSet.Unicode)] static extern bool PlaySystem(string name, nint module, uint flags);
    [DllImport("user32")] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern void mouse_event(uint flags, int x, int y, uint data, nint extra);
    [DllImport("user32")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32")] static extern nint WindowFromPoint(Point p);
    [DllImport("user32")] static extern nint GetAncestor(nint h, uint flag);
    [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")] static extern nint FindWindow(string? cls, string title);
    [DllImport("user32")] static extern bool PrintWindow(nint h, nint dc, uint flags);
    [DllImport("user32")] static extern bool GetWindowRect(nint h, out Box r);
    struct Box { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] static extern void keybd_event(byte key, byte scan, uint flags, nint extra);
}

/// <summary>Like an advert in the corner: on top, without taking the focus.</summary>
sealed class Quiet : Form { protected override bool ShowWithoutActivation => true; }

sealed class Trial
{
    readonly Options _options = new();
    Watcher _w;
    public Trial() => _w = new(_options);
    int _failed;

    public int Run(string? part)
    {
        if (part is null or "logic") Logic();
        if (part == "logic") return _failed;
        _w.Start();
        Thread.Sleep(1500);
        string me = Environment.ProcessPath!;
        if (part is null or "choice")
            Try("window the user asked for is not blamed", 5, () => Start(me, "act choose"),
                (p, h) => h.Kind == Kind.FocusByUser && h.Who?.Pid == p && h.Detail.Contains("Probe chosen"));
        if (part is null or "sound")
        {
            foreach (int ms in new[] { 100, 250, 1000 })
                Try($"tone {ms} ms, own program", 5, () => Start(me, $"act tone {ms}"), (p, h) => h.Kind == Kind.Sound && h.Who?.Pid == p);
            Try("Windows beep: heard", 3, () => Start(me, "act beep"), (p, h) => h.Kind == Kind.SystemSound);
            Toast();
            Try("sound of a message box", 3, () => Start(me, "act box"), (p, h) => h.Kind == Kind.SystemSound
                && SystemSoundSource.Find(h.Time, [], _w.Since(h.Time.AddSeconds(-2))) is (not null, "window")
                && _w.Since(h.Time.AddSeconds(-2)).Any(x => x.Kind == Kind.WindowOpened && x.Who?.Pid == p));
        }
        if (part is null or "console")
        {
            Pairs();
            Try("black window, cmd /c exit", 8, () => Start("cmd.exe", "/c exit", true), (p, h) => h.Kind == Kind.WindowVanished && h.Who?.Pid == p);
            Try("black window, cmd 300 ms", 5, () => Start("cmd.exe", "/c ping -n 1 -w 300 192.0.2.1 >nul", true), (p, h) => h.Kind == Kind.WindowVanished && h.Who?.Pid == p);
        }
        if (part == "popup") Popup(me);
        if (part?.StartsWith("hidden") == true) Hidden(me, part);
        if (part is "block" or "blocksound") BlockSound(me);
        if (part is "block" or "blockwindow") BlockWindow(me);
        if (part is null or "windows")
        {
            foreach (int ms in new[] { 1, 30, 100, 500 })
                Try($"window gone after {ms} ms", 5, () => Start(me, $"act window {ms}"), (p, h) => h.Kind == Kind.WindowVanished && h.Who?.Pid == p);
            Try("focus taken", 5, () => Start(me, "act steal"), (p, h) => (h.Kind == Kind.FocusTaken || h.AfterChoice) && h.Who?.Pid == p);
            Popup(me);
        }
        Console.WriteLine($"windows lost: {_w.Windows.Lost}, sound error: {_w.Sounds.Error ?? "none"}");
        _w.Dispose();
        return _failed;
    }

    /// <summary>Goes on as soon as the act was seen and its program has ended; waits up to 4 seconds before calling it a miss.</summary>
    void Try(string name, int times, Func<int> act, Func<int, Happening, bool> good)
    {
        int ok = 0;
        var notes = new List<string>();
        for (int i = 0; i < times; i++)
        {
            var from = DateTime.Now;
            int pid = act();
            bool hit = false;
            for (int t = 0; t < 40 && !hit; t++) { Thread.Sleep(100); hit = _w.Since(from).Any(h => good(pid, h)); }
            for (int t = 0; t < 30 && Alive(pid); t++) Thread.Sleep(100);
            Thread.Sleep(500);
            if (hit) ok++;
            else notes.Add($"   pid {pid}: " + string.Join(" | ", _w.Since(from).Select(h => $"{h.Kind} {h.Who?.Exe}:{h.Who?.Pid} {h.Detail}")));
        }
        if (ok < times) _failed++;
        Console.WriteLine($"{(ok == times ? "OK  " : "MISS")} {name}: {ok}/{times}");
        foreach (var n in notes) Console.WriteLine(n);
    }

    /// <summary>Two black windows at the same moment: each must get its own program.</summary>
    void Pairs()
    {
        int ok = 0;
        for (int i = 0; i < 5; i++)
        {
            var from = DateTime.Now;
            int a = Start("cmd.exe", "/c ping -n 2 -w 300 127.0.0.1 >nul", true), b = Start("cmd.exe", "/c ping -n 2 -w 300 127.0.0.1 >nul & rem second", true);
            Thread.Sleep(2800);
            var opened = _w.Since(from).Where(h => h.Kind == Kind.WindowOpened && h.Window != 0).ToList();
            if (opened.Count(h => h.Who?.Pid == a && h.Sure) == 1 && opened.Count(h => h.Who?.Pid == b && h.Sure) == 1) ok++;
            else Console.WriteLine($"   wanted {a} and {b}: " + string.Join(" | ", opened.Select(h => $"{h.Who?.Exe}:{h.Who?.Pid} sure {h.Sure} {h.Detail}")));
        }
        if (ok < 5) _failed++;
        Console.WriteLine($"{(ok == 5 ? "OK  " : "MISS")} two black windows at once, each named: {ok}/5");
    }

    void Check(string name, bool ok) { if (!ok) _failed++; Console.WriteLine($"{(ok ? "OK  " : "MISS")} {name}"); }

    void Logic()
    {
        Check("website of a Chrome notification", NotificationLog.SiteIn("Chrome", "0|0|Default|0|https://News.example.com/|p#https://news.example.com/#0") == "news.example.com");
        Check("website of an Edge notification", NotificationLog.SiteIn("MSEdge", "0|0|Default|0|https://shop.example.org:8443/a?b=c|x") == "shop.example.org");
        Check("browser extension", NotificationLog.SiteIn("Chrome", "0|0|Default|0|chrome-extension://abc/|x") == "(browser extension)");
        Check("version of a release", Updates.VersionIn("/Husnexa/Who-Did-That/releases/tag/v1.10.2") == new Version(1, 10, 2) && new Version(1, 10, 2) > new Version(1, 9, 9));
        Check("anything else is no version", new[] { "", "/Husnexa/Who-Did-That/releases", "/x/releases/tag/v2", "/x/releases/tag/v1.2.0-beta" }.All(a => Updates.VersionIn(a) == null));
        Check("an app for all users is updated for all users", Updates.IsForAll(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\Who Did That\WhoDidThat.exe") && !Updates.IsForAll(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + @"\Programs\Who Did That\WhoDidThat.exe"));
        var know = new Options { ShowUnknown = true };
        Answer Did(string name, int ago = 1, string? path = null) => new(DateTime.Now.AddSeconds(-ago), name, "made a sound", "", "", path, null) { Kind = Kind.Sound };
        string? Up(params Answer[] a) => new Alerts(know).Next(a, DateTime.Now, @"C:\front.exe")?.Who;
        Check("unknown program brings up the card", Up(Did("Ad")) == "Ad");
        var named = new Options { ShowUnknown = true };
        string? Of(string path, string name = "Tool") => new Alerts(named).Next([Did(name, 1, path)], DateTime.Now, null)?.Who;
        Alerts.Set(named, "Tool", true);
        Check("ticked by its name alone, a program is known", Of(@"C:\Apps\Tool\app-1.0.9\tool.exe") == null && named.KnownPlaces.Count == 0);
        Check("its place is noted once", Alerts.Learn(named, [Did("Tool", 1, @"C:\Apps\Tool\app-1.0.9\tool.exe")]) && !Alerts.Learn(named, [Did("Tool", 1, @"C:\Other\tool.exe")]));
        Check("a newer version and a helper beside it are known too", Of(@"C:\Apps\Tool\app-1.12.0\tool.exe") == null && Of(@"C:\apps\tool\app-2.0.1\bin\helper.exe") == null);
        Check("another file with the same name is not", Of(@"C:\Users\me\Downloads\tool.exe") == "Tool" && Of(@"C:\Apps\Tool\app-1.0.9x\tool.exe") == "Tool" && Alerts.Pretends(named, Did("Tool", 1, @"C:\Temp\tool.exe")));
        Alerts.Set(named, Did("Tool", 1, @"C:\Users\me\Downloads\tool.exe"), true);
        Check("until the user says so", Of(@"C:\Users\me\Downloads\tool.exe") == null && Of(@"C:\Apps\Tool\app-3.0\tool.exe") == null);
        var helper = Did("PowerShell", 1, @"C:\Windows\powershell.exe") with { Behind = "Tool", BehindProgram = @"C:\Temp\tool.exe" };
        Check("nor behind a helper", new Alerts(named).Next([helper], DateTime.Now, null) != null && new Alerts(named).Next([helper with { BehindProgram = @"C:\Apps\Tool\app-3.0\tool.exe" }], DateTime.Now, null) == null);
        Alerts.Set(named, "Tool", false);
        Check("taken off the list, its places are forgotten", named.KnownPlaces.Count == 0 && Of(@"C:\Apps\Tool\app-3.0\tool.exe") == "Tool");
        Check("a headset pulled out while a program plays", FakeSound.Try());
        Alerts.Set(know, "claude", true);
        Check("known program does not", Up(Did("Claude")) == null);
        Check("an unknown one beside a known one does", Up(Did("Claude"), Did("Ad", 2)) == "Ad");
        Check("started by a known program does not", Up(Did("PowerShell") with { Behind = "Claude" }) == null);
        Check("a guess, a click or an old sound does not", Up(Did("Ad") with { Certainty = Certainty.Maybe }, Did("Ad") with { Certainty = Certainty.None }, Did("Ad") with { AfterClick = true }, Did("Ad", 9)) == null);
        Check("sound of the program in front does not", Up(Did("Ad", 1, @"C:\Front.exe")) == null);
        var twice = new Alerts(know);
        Check("the same one only once in two minutes", twice.Next([Did("Ad")], DateTime.Now, null) != null && twice.Next([Did("Ad")], DateTime.Now, null) == null && twice.Next([Did("Ad", -130)], DateTime.Now.AddSeconds(131), null) != null);
        var newer = new Version(9, 9, 9);
        var heard = new Options { ToldVersion = "9.9.9", ToldOn = DateTime.Now };
        Check("a new version is told once, again after a week, never when switched off", Updates.ShouldTell(new Options(), newer, DateTime.Now) && !Updates.ShouldTell(heard, newer, DateTime.Now.AddDays(6))
            && Updates.ShouldTell(heard, newer, DateTime.Now.AddDays(8)) && Updates.ShouldTell(heard, new Version(9, 10, 0), DateTime.Now) && !Updates.ShouldTell(new Options { Updates = false }, newer, DateTime.Now));
        Check("websites are read from what is typed", Alerts.Site("https://www.Facebook.com/x?y") == "facebook.com" && Alerts.Site("web.whatsapp.com") == "web.whatsapp.com" && new[] { "spotify", "notepad.exe", "a b.com", "", ".com" }.All(t => Alerts.Site(t) == null));
        Alerts.Set(know, "facebook.com", true);
        Answer Site(string s) => Did(s) with { Kind = Kind.Notification };
        var ting = Did("Google Chrome") with { Kind = Kind.SystemSound };
        Check("known website, also with www, does not", Up(Site("www.facebook.com")) == null && Up(Site("facebook.com")) == null && Up(Site("notfacebook.com")) == "notfacebook.com");
        Check("nor does the ting of its notification", Up(ting, Site("www.facebook.com")) == null);
        Check("the ting of an unknown website does", Up(ting, Site("ads.example")) != null);
        Alerts.Set(know, "Claude", false);
        Check("taken off the list it does again", Up(Did("Claude")) == "Claude");
        know.ShowUnknown = false;
        Check("switched off nothing comes up", Up(Did("Ad")) == null);
        string path = NotificationLog.FilePath, list = Path.Combine(Path.GetTempPath(), $"wdt-{Environment.ProcessId}.db");
        NotificationLog.FilePath = list;
        Check("no list of notifications is no reason to stop", NotificationLog.LastWrite() == null);
        using (var held = new FileStream(list + "-wal", FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            var first = NotificationLog.LastWrite();
            Thread.Sleep(50);
            held.WriteByte(1);
            held.Flush();
            Check("a write to the list shows while Windows keeps it open", first != null && NotificationLog.LastWrite() > first);
        }
        File.Delete(list + "-wal");
        NotificationLog.FilePath = path;
        Check("other apps have no website", NotificationLog.SiteIn("Mail", "https://example.com/") == null);

        var now = DateTime.Now;
        var who = new ProcessFacts(999999, 0, now, "ad.exe", @"C:\none\ad.exe", "", "Ad Program");
        Happening H(Kind k, nint window) => new(now, k, who, "", 0.2) { Window = window, Uninvited = true, Title = "Hello" };
        Happening[] seen = [H(Kind.Sound, 0), H(Kind.SystemSound, 0) with { Who = null }, H(Kind.WindowVanished, 1), H(Kind.FocusTaken, 2), H(Kind.WindowOpened, 3)];
        Note[] notes = [new("Chrome", now.AddSeconds(-60), "a.example")];
        int Count(Action<Options> change) { var o = new Options(); change(o); return Answers.Make(seen, notes, o, _w.Processes, x => x).Count; }
        Check("all options on: 6 answers", Count(_ => { }) == 6);
        foreach (var (name, off) in new (string, Action<Options>)[] { ("sounds", o => o.Sounds = false), ("Windows sounds", o => o.WindowsSounds = false),
            ("vanished windows", o => o.VanishedWindows = false), ("focus", o => o.FocusTaken = false), ("popups", o => o.Popups = false), ("notifications", o => o.Notifications = false) })
            Check($"option off takes only its own away: {name}", Count(off) == 5);
        Answer A(string w, Kind k, Certainty c) => new(now, w, "made a sound", "", "", null, null) { Kind = k, Certainty = c };
        Check("speaks plainly", A("Paint", Kind.Sound, Certainty.Sure).Spoken == ("It was Paint.", "It made a sound."));
        Check("says probably", A("Paint", Kind.SystemSound, Certainty.Probable).Spoken == ("It was probably Paint.", "It made a sound."));
        Check("admits when it is not sure", A("Windows", Kind.SystemSound, Certainty.None).Spoken.Who == "I am not sure yet.");
        Check("part of an app gets a readable name", NotificationLog.NameOf("Made.Up_abc!Part_7") == "Made.Up");
        var up = new ProcessFacts(-5, -6, now, "cmd.exe", null, null, "Command Prompt");
        Check("nobody is blamed when the starter is unknown", Answers.Behind(up, new ProcessTable()) == null);
        // 1 asks for the sounds, 2 (with sound loaded) wakes at each of them, 3 is always awake.
        var guess = new SoundSuspects();
        static Dictionary<int, WhoDidThat.Core.Trace> At(params (int Pid, int Tick)[] on) => new[] { 1, 2, 3 }.ToDictionary(p => p, p => new WhoDidThat.Core.Trace(on.Where(x => x.Pid == p).Select(x => (x.Pid * 10, x.Tick, 1)).ToList(), 0));
        for (int i = 0; i < 100; i++) guess.Ordinary(At((3, 0)));
        guess.Ring(now, true, At((1, 0), (2, 0), (3, 0)), new HashSet<int> { 2 });
        var second = guess.Ring(now.AddSeconds(5), true, At((1, 0), (2, 0), (3, 0)), new HashSet<int> { 2 });
        Check("the sender of a Windows sound is named at its second sound", second[0].Pid == 1 && second[0].CanBeNamed);
        guess = new SoundSuspects();
        for (int i = 0; i < 100; i++) guess.Ordinary(At((3, 0)));
        for (int i = 0; i < 5; i++) second = guess.Ring(now.AddSeconds(i), true, At((2, 1), (3, 0)), new HashSet<int> { 2 });
        Check("a program that wakes at every sound is not blamed", !second.Any(x => x.CanBeNamed));
        // Found on a busy PC: 1 has another part (thread 11) that is often awake, also at sounds of others.
        guess = new SoundSuspects();
        static Dictionary<int, WhoDidThat.Core.Trace> Parts(params int[] threads) => new() { [1] = new(threads.Select(x => (x, 0, 1)).ToList(), 0) };
        for (int i = 0; i < 100; i++) guess.Ordinary(i % 4 == 0 ? Parts(11) : Parts());
        for (int i = 0; i < 10; i++) guess.Known(9, i % 4 == 0 ? Parts(11) : Parts());
        guess.Ring(now, true, Parts(10), new HashSet<int>());
        Check("a program that is often awake anyway is still found", guess.Ring(now.AddSeconds(5), true, Parts(10), new HashSet<int>())[0].CanBeNamed);
        // The other way round: it wakes at every sound of others, each time with another part.
        guess = new SoundSuspects();
        for (int i = 0; i < 100; i++) guess.Ordinary(Parts());
        for (int i = 0; i < 10; i++) guess.Known(9, Parts(20 + i));
        bool blamed = false;
        for (int i = 0; i < 6; i++) blamed |= guess.Ring(now.AddSeconds(i * 5), true, Parts(40 + i), new HashSet<int>())[0].CanBeNamed;
        Check("a program that wakes at every sound with changing parts is not blamed", !blamed);
        // The record of Windows: 70 asks for a sound, 80 calls for something else and is answered at once, 90 does so meanwhile.
        var told = new List<int>();
        var judge = new AskerJudge((pid, _, _) => told.Add(pid)) { Player = 50, SoundService = 60 };
        void Call(uint id, int from, int to, int thread, long at) { judge.Sent(id, from, from * 10, at); judge.Received(id, to, thread, at + 100); }
        Call(1, 80, 50, 501, 1000); Call(2, 50, 80, 800, 2000); judge.Sent(3, 50, 501, 2500);
        Call(4, 60, 50, 502, 4000);
        Check("a call that has nothing to do with sound blames nobody", told.Count == 0);
        Call(5, 70, 50, 501, 10_000);
        Call(6, 90, 50, 503, 11_000); judge.Sent(7, 50, 503, 11_500);
        Call(8, 50, 60, 600, 20_000); Call(9, 60, 50, 502, 21_000);
        Check("who asked Windows' player for a sound is found at once, and once", told is [70]);
        Call(10, 70, 50, 501, 30_000); Call(11, 50, 60, 600, 30_000_000);
        Check("an old call is not taken for the sound", told.Count == 1);
        told.Clear();
        for (int i = 0; i < 60; i++) Call(100, 71, 60, 600, 100_000_000 + i * 200_000);
        Check("a volume control that calls the sound service all the time is not taken for a sound", told.Count == 0);
        for (int i = 0; i < 40; i++) Call(100, 72, 60, 600, 200_000_000 + i * 5_000);
        Check("a program that begins to play by itself is noticed, once", told is [72]);
        Check("a sound belongs to what was asked just before it", Watcher.Fits(now, now.AddMilliseconds(60)) && Watcher.Fits(now, now.AddMilliseconds(700)) && !Watcher.Fits(now, now.AddSeconds(2)) && !Watcher.Fits(now, now.AddMilliseconds(-200)));
        Answer Ting(ProcessFacts? asker, params Note[] beside) => Answers.Make([H(Kind.SystemSound, 0) with { Who = asker }], beside, new Options { Notifications = false }, _w.Processes, x => x)[0];
        Check("an exact name is said without probably", Ting(who).Spoken.Who == "It was Ad Program." && Ting(null).Certainty == Certainty.None);
        var shell = who with { Path = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\explorer.exe" };
        Check("a notification beside the sound counts only when Windows itself asked", Ting(who, new Note("Mail", now, null)).Who == "Ad Program" && Ting(shell, new Note("Mail", now, null)).Who == "Mail");
        using (var none = new Watcher { ListenWith = @"C:\none\none.exe" }) Check("without the permission exact names stay off", !none.Exact.Start() && !none.Exact.On && !none.Exact.Asking);
        Check("exact names are off until the user wants them", !new Options().ExactNames);
        var advert = new Happening(now, Kind.WindowOpened, new(5, 1, now, "ad.exe", @"C:\Ad\ad.exe", "", "Ad"), "") { Class = "Card", Title = "5 new offers", Width = 300, Height = 160, Uninvited = true };
        Check("a window of a browser or of Windows cannot be blocked", Blocks.ForWindow(advert, null) != null
            && Blocks.ForWindow(advert with { Who = advert.Who! with { Exe = "chrome.exe" } }, null) == null
            && Blocks.ForWindow(advert with { Who = advert.Who! with { Path = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\explorer.exe" } }, null) == null);
        var chosen = new Options();
        var blocks = new Blocks(chosen, () => { });
        blocks.Set(Blocks.ForWindow(advert, null)!, true);
        blocks.Set(Blocks.ForWindow(advert with { Title = "7 new offers" }, null)!, false);
        Check("undo finds the same block again, and it stays in the list", chosen.Blocked is [{ On: false }]);
        string kept = Path.GetTempFileName();
        chosen.Save(kept);
        Check("blocks are remembered", Options.Load(kept).Blocked is [{ On: false, Title: "# new offers" }]);
        File.Delete(kept);
        var keys = Words.Load("ur").Keys.Order().ToList();
        static string Holes(string x) => string.Concat(System.Text.RegularExpressions.Regex.Matches(x, @"\{\d\}").Select(m => m.Value).Distinct().Order());
        foreach (var (code, _) in Words.Languages.Skip(1))
        {
            var map = Words.Load(code);
            Check($"language {code}: {map.Count} texts, none empty or missing", map.Keys.Order().SequenceEqual(keys) && map.All(x => x.Value.Length > 0 && Holes(x.Key) == Holes(x.Value)));
        }
        blocks.Remove(chosen.Blocked[0]);
        var silent = new WhoDidThat.Core.Block { Kind = BlockKind.Sound, Name = "Ad", Target = @"C:\Ad\ad.exe", Changed = true };
        blocks.Set(silent, true);
        blocks.Remove(silent);
        Check("a removed block is gone from the list, and stays known until its sound is back", blocks.Listed.Count == 0 && chosen.Blocked is [{ On: false, Changed: true }]);
        blocks.Set(silent, true);
        Check("what was removed can be blocked again", blocks.Listed is [{ On: true }]);
        var black = new Happening(now, Kind.WindowVanished, new(6, 1, now, "cmd.exe", @"C:\Tool\cmd.exe", "cmd /c secret", "Tool"), "") { Class = "ConsoleWindowClass", Width = 300, Height = 160 };
        Check("a command line is not written down", Blocks.ForWindow(black, null) is { Command: ['#', ..] mark } && !mark.Contains("secret"));
        string? temp = Environment.GetEnvironmentVariable("TMP");
        string place = Path.Combine(Path.GetTempPath(), $"wdt-{Guid.NewGuid():N}"), parts = Path.Combine(place, ".net");
        foreach (string d in new[] { "WhoDidThat-Portable-1.0.0", "WhoDidThat-Portable-9.9.9", "WhoDidThat-Portable-mine", "OtherApp" })
        {
            Directory.CreateDirectory(Path.Combine(parts, d, "x"));
            File.WriteAllText(Path.Combine(parts, d, "x", "part.dll"), "");
        }
        Environment.SetEnvironmentVariable("TMP", place);
        Updates.Tidy(Path.Combine(place, "WhoDidThat-Portable-9.9.9.exe"));
        Environment.SetEnvironmentVariable("TMP", temp);
        Check("only the unpacked parts of older portable versions are cleared away", Directory.GetDirectories(parts).Select(d => Path.GetFileName(d)).Order().SequenceEqual(["OtherApp", "WhoDidThat-Portable-9.9.9", "WhoDidThat-Portable-mine"]));
        Directory.Delete(place, true);
        string odd = Path.GetTempFileName();
        bool stands = true;
        foreach (string text in new[] { "", "{", "null", "{\"Blocked\":null,\"Known\":null,\"Language\":null,\"Theme\":null,\"ToldVersion\":null,\"Keys\":null,\"Minutes\":2000000000}", "{\"Blocked\":[null,{\"Kind\":2,\"Target\":null,\"Command\":\"cmd /c secret\",\"Hidden\":null}],\"Known\":[null]}" })
        {
            File.WriteAllText(odd, text);
            var o = Options.Load(odd);
            var b = new Blocks(o, () => { });
            b.Rest();
            Words.Use(o.Language);
            stands &= b.Listed.Count == (text.Contains("secret") ? 1 : 0) && b.Listed.TrueForAll(x => x.Command == Blocks.Fingerprint("cmd /c secret")) && !Alerts.Knows(o, "x") && o.Minutes <= 60 && o.Save(odd) && !File.ReadAllText(odd).Contains("secret");
        }
        Words.Use("en");
        File.Delete(odd);
        Check("a damaged options file does not stop the app", stands);
        string file = Path.Combine(Path.GetTempPath(), $"wdt-{Guid.NewGuid():N}.json");
        new Options { WebsiteNames = true, Popups = false, Minutes = 30 }.Save(file);
        var back = Options.Load(file);
        File.Delete(file);
        Check("options are remembered", back is { WebsiteNames: true, Popups: false, Minutes: 30, Sounds: true });
        var real = NotificationLog.Since(now.AddDays(-3), out var error, true);
        Check($"notification list opens with the website option on ({real.Count} found, {real.Count(n => n.Site != null)} with a site) {error}", error == null || !File.Exists(NotificationLog.FilePath));
    }

    /// <summary>
    /// For a desktop of its own that nobody sees: the user's clicks do not reach it, so they are pretended, at exact times.
    /// Judged by the sentences the user would read.
    /// </summary>
    void Hidden(string me, string part)
    {
        // Whoever sits at the PC meanwhile is not the user of this desktop.
        _w.Choice.SinceInput = () => TimeSpan.FromMinutes(1);
        const string alone = "opened a window by itself", after = "opened a window right after your click";
        using var other = Process.Start(new ProcessStartInfo("cmd.exe", "/c pause") { CreateNoWindow = true, RedirectStandardInput = true })!;
        Thread.Sleep(300);
        // What the user would read while the window is still there, and only about the window that is meant.
        List<Answer> Told(DateTime from, int pid, bool closed) => Answers.Make(_w.Since(from).Where(h => h.Who?.Pid == pid && (closed || h.Kind != Kind.WindowVanished) && h.Title != "Probe first").ToList(), [], new Options(), _w.Processes, x => x);
        string All(DateTime from) => string.Join(" | ", _w.Since(from).Select(h => $"{h.Time:ss.fff} {h.Kind} {h.Who?.Exe}:{h.Who?.Pid} alone {h.Uninvited} after {h.AfterChoice} {h.Title}"));
        void Many(string name, int times, Func<(DateTime From, int Pid)> act, Func<List<Answer>, bool> good)
        {
            int ok = 0;
            for (int i = 0; i < times; i++)
            {
                var (from, pid) = act();
                Wait(pid);
                Thread.Sleep(150);
                var told = Told(from, pid, name.StartsWith("window gone"));
                if (good(told)) ok++; else Console.WriteLine($"   {pid}: said [{string.Join("; ", told.Select(a => a.Title))}] saw {All(from)}");
            }
            Check2($"{name}: {ok}/{times}", ok == times);
        }
        (DateTime, int) Popup(int before, int later = 0)
        {
            Thread.Sleep(before >= 0 ? 0 : 1600);
            var from = DateTime.Now;
            int pid = Start(me, "act popup 700");
            if (before < 0 && later == 0) return (from, pid);
            // Clicks go on until the window is there, or begin only when it is.
            nint shown = 0;
            for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < 5000 && shown == 0; Thread.Sleep(3))
            {
                if (later == 0) _w.Choice.Pretend(other.Id);
                shown = _w.Since(from).FirstOrDefault(h => h.Who?.Pid == pid && h.Window != 0)?.Window ?? 0;
            }
            if (later > 0) { Thread.Sleep(later); _w.Choice.Pretend(other.Id); }
            return (from, pid);
        }
        (DateTime, int) Asked(string act, int delay, Func<int, int> clicked)
        {
            Thread.Sleep(1600);
            var from = DateTime.Now;
            using var p = Process.Start(new ProcessStartInfo(me, $"act {act} {delay}") { CreateNoWindow = true, RedirectStandardOutput = true })!;
            p.StandardOutput.ReadLine();
            from = DateTime.Now;
            _w.Choice.Pretend(clicked(p.Id));
            return (from, p.Id);
        }
        bool Whole(List<Answer> told, string sentence) => told.Exists(a => a.Title.Contains(sentence) && a.Program == me && a.HowToStop.Length > 0 && a.Block != null);

        if (part is "hidden" or "hidden1")
        {
            foreach (int ms in new[] { 1, 30, 100, 500 })
                Many($"window gone after {ms} ms", 10, () => { var from = DateTime.Now; return (from, Start(me, $"act window {ms}")); }, t => t.Exists(a => a.Title.Contains("and closed it after")));
            Many("advert while the user does nothing", 10, () => Popup(-1), t => Whole(t, alone));
        }
        if (part is "hidden" or "hidden2")
        {
            Many("advert while the user clicks in another program", 15, () => Popup(0), t => Whole(t, after));
            Many("advert, and a click elsewhere just after it", 15, () => Popup(-1, 20), t => Whole(t, alone));
        }
        if (part is "hidden" or "hidden3" or "hidden5")
        {
            foreach (int ms in part == "hidden3" ? [60] : part == "hidden5" ? [400] : new[] { 60, 400 })
                Many($"window the user asked for, {ms} ms after the click, is not blamed", 10, () => Asked("asked", ms, pid => pid), t => t.Count == 0);
        }
        if (part is "hidden" or "hidden6")
        {
            Many("window a second after a click in another program", 10, () => Asked("asked", 1000, _ => other.Id), t => Whole(t, alone));
        }
        if (part is "hidden" or "hidden7")
        {
            // The same program in another folder, so that it is a stranger. Its name says that it is the desktop.
            string folder = Path.Combine(Path.GetTempPath(), "wdt-desktop");
            Directory.CreateDirectory(folder);
            foreach (string file in Directory.GetFiles(Path.GetDirectoryName(me)!)) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), true);
            foreach (string name in new[] { "explorer.exe", "late.exe" }) File.Copy(me, Path.Combine(folder, name), true);
            bool Card(List<Answer> t) => new Alerts(new Options { ShowUnknown = true }).Next(t.Select(a => a with { Time = DateTime.Now }).ToList(), DateTime.Now, null) != null;
            const string busy = "opened a window while you were using it";
            _w.Choice.SinceInput = () => TimeSpan.FromSeconds(1);
            Many("dialog a second after the click in its own program is left out", 5, () => Asked("asked", 1200, pid => pid), t => t.Count == 0);
            Many("slow dialog of the program in use is told without blame, and no card comes up", 5, () => Asked("asked", 2200, pid => pid), t => t.Count == 1 && Whole(t, busy) && !Card(t));
            Many("advert of the program in use, in the corner of the screen, brings up the card", 5, () => Asked("askedcorner", 2200, pid => pid), t => Whole(t, busy) && Card(t));
            Many("a stranger's window while the user works in another program is still blamed", 5, () =>
            {
                Start(me, "act asked 3000");
                Thread.Sleep(1900);
                var from = DateTime.Now;
                return (from, Start(Path.Combine(folder, Path.GetFileName(me)), "act popup 700"));
            }, t => t.Exists(a => a.Title.Contains(alone)) && Card(t));
            _w.Choice.SinceInput = () => TimeSpan.FromMinutes(1);
            Many("a window of the program in front, long after the last input, came by itself", 5, () => Asked("asked", 2200, pid => pid), t => Whole(t, alone) && Card(t));
            _w.Choice.SinceInput = () => TimeSpan.FromSeconds(1);
            foreach (bool asked in new[] { true, false })
                Many(asked ? "a program the user opened may take three seconds; only its second window is told" : "a program that nobody opened is blamed for its first window", 3, () =>
                {
                    Thread.Sleep(2100);
                    using var p = Process.Start(new ProcessStartInfo(Path.Combine(folder, "explorer.exe"), "act opener 3000") { CreateNoWindow = true, RedirectStandardOutput = true })!;
                    p.StandardOutput.ReadLine();
                    var from = DateTime.Now;
                    if (asked) _w.Choice.Pretend(other.Id);
                    int pid = 0;
                    for (int i = 0; i < 80 && pid == 0; i++) { Thread.Sleep(100); pid = _w.Since(from).FirstOrDefault(h => h.Who?.Exe == "late.exe")?.Who?.Pid ?? 0; }
                    Wait(pid);
                    try { p.Kill(); } catch (InvalidOperationException) { }
                    return (from, pid);
                }, t => asked ? t.Count == 1 && t[0].Title.Contains(busy) && t[0].Reason.Contains("Probe offer") && !Card(t) : t.Exists(a => a.Title.Contains(alone) && a.Reason.Contains("Probe late")) && Card(t));
            Thread.Sleep(500);
            try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (part is "hidden" or "hidden4")
        {
            Many("focus taken", 10, () => { Thread.Sleep(1800); var from = DateTime.Now; return (from, Start(me, "act steal")); }, t => t.Exists(a => a.Kind == Kind.FocusTaken));
            // Closes from 165 to 300 ms after the other begins. A copy in another folder, so the two do not belong together.
            int closes = 150;
            string folder = Path.Combine(Path.GetTempPath(), "wdt-closer"), copy = Path.Combine(folder, Path.GetFileName(me));
            Directory.CreateDirectory(folder);
            foreach (string file in Directory.GetFiles(Path.GetDirectoryName(me)!)) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), true);
            Many("focus taken just when the window in front closes", 10, () =>
            {
                using var p = Process.Start(new ProcessStartInfo(copy, $"act closer {closes += 15}") { CreateNoWindow = true, RedirectStandardOutput = true })!;
                p.StandardOutput.ReadLine();
                var from = DateTime.Now;
                return (from, Start(me, "act steal"));
            }, t => t.Exists(a => a.Kind == Kind.FocusTaken));
        }
        other.Kill();
        if (part is "hidden" or "hidden4") try { Directory.Delete(Path.Combine(Path.GetTempPath(), "wdt-closer"), true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>An advert-like window in the corner. The final sentence is checked, not only the event.</summary>
    void Popup(string me)
    {
        int ok = 0;
        Answer? said = null;
        for (int i = 0; i < 5; i++)
        {
            var from = DateTime.Now;
            while (_w.Choice.Since < TimeSpan.FromSeconds(2) && DateTime.Now - from < TimeSpan.FromSeconds(8)) Thread.Sleep(100);
            from = DateTime.Now;
            int pid = Start(me, "act popup 6000");
            Thread.Sleep(1500);
            var answers = Answers.Make(_w.Since(from).Where(h => h.Who?.Pid == pid).ToList(), [], new Options(), _w.Processes, x => x);
            var a = answers.FirstOrDefault(a => a.Title.Contains("opened a window by itself"));
            if (a?.HowToStop.Length > 0 && a.Program == me) { ok++; said = a; }
            else Console.WriteLine($"   pid {pid}: " + string.Join(" | ", _w.Since(from).Where(h => h.Who?.Pid == pid).Select(h => $"{h.Kind} uninvited {h.Uninvited} {h.Detail}")) + " => " + string.Join(" | ", answers.Select(x => $"{x.Title}; {x.HowToStop}; {x.Program}")));
            try { Process.GetProcessById(pid).Kill(); } catch (ArgumentException) { }
        }
        if (ok < 5) _failed++;
        Console.WriteLine($"{(ok == 5 ? "OK  " : "MISS")} advert-like window named, with how to stop it: {ok}/5\n   {said?.Title} | {said?.Reason} | {said?.HowToStop}");
    }

    void Check2(string name, bool good) { Console.WriteLine($"{(good ? "OK  " : "MISS")} {name}"); if (!good) _failed++; }

    /// <summary>Each thing is blocked, taken back and blocked again. Another watcher, which blocks nothing, says what really happened.</summary>
    void BlockSound(string me)
    {
        using var judge = new Watcher();
        judge.Start();
        Thread.Sleep(1000);
        var output = SoundWatch.Output();
        bool Heard(string act, Kind kind) { var from = DateTime.Now; float before = 0, loud = 0; for (int i = 0; i < 10; i++) { before = Math.Max(before, output()); Thread.Sleep(20); } int pid = Start(me, act); for (int i = 0; i < 100; i++) { loud = Math.Max(loud, output()); Thread.Sleep(15); } Console.WriteLine($"     at the loudspeaker: {before:0.0000} before, {loud:0.0000} during"); Wait(pid); Thread.Sleep(400); return judge.Since(from).Any(h => h.Kind == kind && (kind == Kind.SystemSound || h.Who?.Pid == pid)); }
        var sound = new WhoDidThat.Core.Block { Kind = BlockKind.Sound, Name = "Probe", Target = me };
        Cycle("sound of a program", sound, () => Heard("act tone 600", Kind.Sound));
        Check2("sound: nothing stays silent after the app has ended", After(sound, () => Heard("act tone 600", Kind.Sound)));
        // As if the app had been ended by force: its options say what it had changed, a fresh one puts it back.
        foreach (var (name, b, act, kind) in new[] { ("a program", sound, "act tone 600", Kind.Sound), ("Windows", new() { Kind = BlockKind.WindowsSounds, Name = "Windows" }, "act beep", Kind.SystemSound) })
        {
            _w.Blocks.Set(b, true); Thread.Sleep(400);
            bool quiet = !Heard(act, kind);
            string kept = System.Text.Json.JsonSerializer.Serialize(_options);
            _w.Dispose();
            var o = System.Text.Json.JsonSerializer.Deserialize<Options>(kept)!;
            new Watcher(o).Lift();
            Check2($"after a forced end, the sound of {name} comes back", quiet && o.Blocked.TrueForAll(x => !x.Changed) && Heard(act, kind));
            _w = new(_options);
            _w.Start();
            Thread.Sleep(1000);
            _w.Blocks.Set(b, false); Thread.Sleep(400);
        }
        Cycle("sounds of Windows", new() { Kind = BlockKind.WindowsSounds, Name = "Windows" }, () => Heard("act beep", Kind.SystemSound));

    }

    void BlockWindow(string me)
    {
        using var judge = new Watcher();
        judge.Start();
        Thread.Sleep(1000);

        // a popup, found the way the app finds it
        double Stays(Func<int> act, out Happening? seen)
        {
            var from = DateTime.Now;
            int pid = act(), seenFor = 0;
            // Looked at every 20 ms, so a window that comes back by itself is noticed.
            for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < 3200; Thread.Sleep(20))
                if (judge.Since(from).Where(h => h.Who?.Pid == pid && h.Window != 0).Select(h => h.Window).Distinct().Any(IsWindowVisible)) seenFor++;
            Wait(pid);
            seen = _w.Since(from).FirstOrDefault(h => h.Who?.Pid == pid && h.Class.Length > 0 && h.Kind is Kind.WindowOpened or Kind.WindowVanished);
            Console.WriteLine($"     on the screen for about {seenFor * 0.031:0.0} s");
            return seenFor * 0.031;
        }
        Stays(() => Start(me, "act popup 2500"), out var advert);
        var close = advert == null ? null : Blocks.ForWindow(advert, null);
        Check2("advert-like window can be blocked", close?.Kind == BlockKind.CloseWindow);
        if (close != null)
        {
            Cycle("advert-like window", close, () => Stays(() => Start(me, "act popup 2500"), out _) > 1.5);
            _w.Blocks.Set(close, true);
            Check2("another window of the same program is left alone", Stays(() => Start(me, "act window 2000"), out _) > 1.5);
            _w.Blocks.Set(close, false);
        }

        // a black window
        const string wait = "/c ping -n 3 127.0.0.1 >nul";
        Stays(() => Black(wait), out var black);
        var hide = black == null ? null : Blocks.ForWindow(black, Answers.Behind(black.Who!, _w.Processes));
        Check2($"black window can be blocked ({hide?.Name})", hide?.Kind == BlockKind.HideWindow);
        if (hide != null)
        {
            Cycle("black window", hide, () => Stays(() => Black(wait), out _) > 1);
            _w.Blocks.Set(hide, true);
            var from = DateTime.Now;
            int pid = Black("/c ping -n 6 127.0.0.1 >nul");
            Thread.Sleep(2000);
            nint w = judge.Since(from).FirstOrDefault(h => h.Kind == Kind.WindowOpened && h.Who?.Pid == pid)?.Window ?? 0;
            bool hidden = w != 0 && !IsWindowVisible(w), alive = Alive(pid);
            _w.Blocks.Set(hide, false);
            Thread.Sleep(500);
            Console.WriteLine($"     window {w}, hidden {hidden}, alive {alive}, visible now {IsWindowVisible(w)}; " + string.Join(" | ", judge.Since(from).Select(h => $"{h.Kind} {h.Who?.Exe}:{h.Who?.Pid} {h.Detail}")));
            Check2("a hidden window goes on working and comes back with Undo", hidden && alive && IsWindowVisible(w));
            Wait(pid);
            // Ended by force: only the options are left, and a fresh app shows the window again.
            nint Hide(out int id)
            {
                var since = DateTime.Now;
                int cmd = id = Black("/c ping -n 7 127.0.0.1 >nul");
                Thread.Sleep(2000);
                return judge.Since(since).FirstOrDefault(h => h.Kind == Kind.WindowOpened && h.Who?.Pid == cmd)?.Window ?? 0;
            }
            _w.Blocks.Set(hide, true);
            w = Hide(out pid);
            hidden = w != 0 && !IsWindowVisible(w);
            var left = JsonSerializer.Deserialize<Options>(JsonSerializer.Serialize(_options))!;
            _w.Blocks.Set(hide, false); // this one forgets it, and the window is put away again as if nobody had
            Thread.Sleep(200);
            ShowWindowAsync(w, 0);
            Thread.Sleep(200);
            bool away = !IsWindowVisible(w);
            new Watcher(left).Lift();
            Thread.Sleep(300);
            Check2("a hidden window comes back after a forced end", hidden && away && IsWindowVisible(w) && left.Blocked.TrueForAll(b => b.Hidden.Count == 0));
            Wait(pid);
            string only = Path.GetTempFileName();
            var alone = JsonSerializer.Deserialize<WhoDidThat.Core.Block>(JsonSerializer.Serialize(hide))!;
            alone.On = true;
            File.WriteAllText(only, JsonSerializer.Serialize(alone));
            using (var failing = Process.Start(new ProcessStartInfo(me, $"act crash {only}") { CreateNoWindow = true, RedirectStandardError = true })!)
            {
                failing.ErrorDataReceived += (_, _) => { };
                failing.BeginErrorReadLine();
                Thread.Sleep(1200);
                w = Hide(out pid);
                hidden = w != 0 && !IsWindowVisible(w);
                failing.WaitForExit(10000);
                Check2("a hidden window comes back when the app fails", hidden && failing.HasExited && IsWindowVisible(w));
            }
            File.Delete(only);
            Wait(pid);
        }
    }

    /// <summary>A real black window. Through conhost, because Windows Terminal would open it on the desktop of the user.</summary>
    int Black(string arguments)
    {
        int host = Start("conhost.exe", "cmd.exe " + arguments);
        for (int i = 0; i < 60; i++, Thread.Sleep(20))
        {
            _w.Processes.Refresh();
            if (_w.Processes.StartedBetween(DateTime.Now.AddSeconds(-5), DateTime.Now).Find(p => p.ParentPid == host && p.Exe.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase)) is { } p) return p.Pid;
        }
        return host;
    }

    void Cycle(string name, WhoDidThat.Core.Block b, Func<bool> happens)
    {
        bool before = happens();
        _w.Blocks.Set(b, true); Thread.Sleep(400);
        // The first time after blocking may still let a moment through; what counts is that it is gone from then on.
        bool first = happens(), blocked = happens();
        _w.Blocks.Set(b, false); Thread.Sleep(400);
        bool undone = happens();
        _w.Blocks.Set(b, true); Thread.Sleep(400);
        bool again = happens();
        _w.Blocks.Set(b, false); Thread.Sleep(400);
        bool last = happens();
        Check2($"{name}: before {S(before)}, blocked {S(first)} {S(blocked)}, undone {S(undone)}, blocked again {S(again)}, undone again {S(last)}", before && !first && !blocked && undone && !again && last);
        static string S(bool x) => x ? "there" : "gone";
    }

    /// <summary>The program was silent when it closed, then the blocking app ends too.</summary>
    static bool After(WhoDidThat.Core.Block b, Func<bool> happens)
    {
        var o = new Options { Blocked = [new() { Kind = b.Kind, Name = b.Name, Target = b.Target }] };
        using (var app = new Watcher(o)) { app.Start(); Thread.Sleep(1500); happens(); if (happens()) Console.WriteLine("     was heard while blocked"); }
        return happens();
    }

    static void Wait(int pid) { for (int t = 0; t < 80 && Alive(pid); t++) Thread.Sleep(100); }
    [DllImport("user32")] static extern bool ShowWindowAsync(nint h, int how);
    [DllImport("user32")] static extern bool IsWindowVisible(nint h);

    static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    void Toast()
    {
        const string script = "[void][Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime];" +
            "$x=[Windows.UI.Notifications.ToastNotificationManager]::GetTemplateContent(0);$x.GetElementsByTagName('text')[0].InnerText='Who Did That: test';" +
            "[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe').Show([Windows.UI.Notifications.ToastNotification]::new($x))";
        var from = DateTime.Now;
        Start("powershell.exe", $"-NoProfile -Command \"{script}\"");
        Thread.Sleep(5000);
        var toasts = NotificationLog.Since(from, out var error);
        Console.WriteLine($"{(toasts.Count > 0 ? "OK  " : "MISS")} notification: {string.Join(", ", toasts.Select(t => $"{NotificationLog.NameOf(t.App)} at {t.Time:HH:mm:ss.fff}"))} {error}");
        foreach (var h in _w.Since(from)) Console.WriteLine($"   {h.Time:HH:mm:ss.fff} {h.Kind} {h.Who?.Exe} {h.Detail}");
        var ring = _w.Since(from).FirstOrDefault(h => h.Kind == Kind.SystemSound);
        var source = ring == null ? (null, "no sound") : SystemSoundSource.Find(ring.Time, toasts, _w.Since(from));
        Console.WriteLine($"{(source.Item2 == "notification" ? "OK  " : "MISS")} its sound is named: {(source.Item1 == null ? "?" : NotificationLog.NameOf(source.Item1))} ({source.Item2})");
        if (toasts.Count == 0 || source.Item2 != "notification") _failed++;
    }

    static int Start(string exe, string arguments, bool ownConsole = false) =>
        Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = ownConsole, CreateNoWindow = !ownConsole })!.Id;
}

/// <summary>How well the sender of a sound played by Windows is found, first by one sound and then as it repeats.</summary>
static class Ting
{
    /// <summary>Writes down what the weighing was given, so it can be judged again later without a sound.</summary>
    static volatile int Sender;
    sealed class Recorder(string file) : SoundSuspects
    {
        readonly StreamWriter _out = new(file) { AutoFlush = true };

        void Put(string what, DateTime time, bool flag, int pid, IReadOnlyDictionary<int, Trace> traces, IEnumerable<int> has)
        {
            lock (_out) _out.WriteLine($"{what}|{time.Ticks}|{flag}|{pid}|{Sender}|{string.Join(",", has)}|" + string.Join(";", traces.Where(t => t.Value.Ran.Count > 0 || t.Value.NewThreads > 0)
                .Select(t => $"{t.Key}:{t.Value.NewThreads}:{string.Join(",", t.Value.Ran.Select(r => $"{r.Thread} {r.Tick} {r.Age}"))}")));
        }
        public override void Ordinary(IReadOnlyDictionary<int, Trace> t) { Put("ordinary", default, false, 0, t, []); base.Ordinary(t); }
        public override List<Suspect> Ring(DateTime time, bool byWindows, IReadOnlyDictionary<int, Trace> t, IReadOnlySet<int> has) { Put("ring", time, byWindows, 0, t, has); return base.Ring(time, byWindows, t, has); }
    }

    public static int Replay(string file)
    {
        var s = new SoundSuspects();
        int sender = 0, n = 0;
        var sum = new SortedDictionary<string, int>();
        foreach (string line in File.ReadLines(file))
        {
            var p = line.Split('|');
            var traces = p[6].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':')).ToDictionary(x => int.Parse(x[0]), x => new Trace(
                x[2].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(y => y.Split(' ')).Select(y => (int.Parse(y[0]), int.Parse(y[1]), int.Parse(y[2]))).ToList(), int.Parse(x[1])));
            if (p[0] == "ordinary") { s.Ordinary(traces); continue; }
            if (int.Parse(p[4]) != sender) (sender, n) = (int.Parse(p[4]), 0);
            var list = s.Ring(new(long.Parse(p[1])), bool.Parse(p[2]), traces, p[5].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet());
            if (sender == 0) continue;
            n++;
            string said = list.FirstOrDefault()?.CanBeNamed != true ? "unsure" : list[0].Pid == sender ? "right" : "WRONG";
            string key = $"sound {n} {said}";
            sum[key] = sum.GetValueOrDefault(key) + 1;
            Console.WriteLine($"{sender} {n} {said,-6} ticks [{(traces.TryGetValue(sender, out var t) ? string.Join(" ", t.Ran.Select(r => r.Tick)) : "")}] {string.Join(", ", list.Take(3).Select(x => $"{(x.Pid == sender ? "SENDER" : x.Pid)} {x.Share:P0}"))}");
        }
        Console.WriteLine(string.Join(", ", sum.Select(x => $"{x.Key}: {x.Value}")));
        return 0;
    }

    public static int Run(string? args)
    {
        if (args?.StartsWith("replay:") == true) return Replay(args[7..]);
        string? file = args?.StartsWith("record:") == true ? args[7..] : null;
        if (file != null) args = "more";
        using var w = new Watcher { Suspects = file == null ? new SoundSuspects() : new Recorder(file) };
        int sender = 0, n = 0;
        var said = new Dictionary<string, int>();
        w.Happened += h =>
        {
            if (h.Kind != Kind.SystemSound) return;
            if (args == "alias" || h.Suspects.FirstOrDefault()?.CanBeNamed != true) Console.WriteLine("      " + w.Processes.Threads(sender, h.Time));
            n++;
            int rank = h.Suspects.ToList().FindIndex(x => x.Pid == sender) + 1;
            var first = h.Suspects.FirstOrDefault();
            string verdict = first?.CanBeNamed != true ? "not certain" : first.Pid == sender ? "RIGHT" : "WRONG";
            said[verdict] = said.GetValueOrDefault(verdict) + 1;
            Console.WriteLine($"   sound {n}: look {w.LastLead:0} ms before; app says {verdict}; sender is {(rank == 0 ? "NOT LISTED" : "no. " + rank)}   " + string.Join(", ", h.Suspects.Select(x => $"{w.Processes.Find(x.Pid)?.Exe} {x.Share:P0}")));
        };
        w.Start();
        // The app runs all day; here it gets a minute to learn who is awake anyway.
        Thread.Sleep(args == "alias" || args == "quick" ? 3000 : 62000);
        // The senders are ordinary programs that have been open for a while before their first sound.
        var ways = args == "alias" ? new[] { "alias" } : args == "more" ? ["form", "beep", "form", "beep", "form", "beep"] : ["beep", "form", "alias"];
        int lead = 9000;
        var senders = ways.Select((way, i) => (way, Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"act {(way == "form" ? "formringer" : "ringer")} {way} {lead + i * 13000}") { CreateNoWindow = true })!)).ToList();
        foreach (var (way, p) in senders)
        {
            n = 0;
            Sender = sender = p.Id;
            Console.WriteLine($"== {way}, sender {sender}");
            p.WaitForExit(40000);
        }
        Console.WriteLine("total: " + string.Join(", ", said.Select(x => $"{x.Key} {x.Value}")));
        return 0;
    }
}

/// <summary>The exact names, live: ordinary programs ask Windows for a sound, each for the first time. Windows asks for the permission once.</summary>
static class Exact
{
    static readonly string Calls = Path.Combine(AppContext.BaseDirectory, "calls.etl");

    /// <summary>With an empty file "record-calls" beside the test program, the calls are also kept for "calls".</summary>
    public static int Listen(string id)
    {
        bool keep = File.Exists(Path.Combine(AppContext.BaseDirectory, "record-calls"));
        void Log(string a) { using var p = Process.Start(new ProcessStartInfo("logman.exe", a) { CreateNoWindow = true })!; p.WaitForExit(); }
        if (keep) Log($"start \"NT Kernel Logger\" -p \"Windows Kernel Trace\" (process,alpc) -o \"{Calls}\" -nb 64 256 -bs 512 -ets");
        int result = ExactNames.Listen(id);
        if (keep) Log("stop \"NT Kernel Logger\" -ets");
        return result;
    }

    public static int Run(string? exe)
    {
        using var w = new Watcher { ListenWith = exe };
        w.Start();
        Console.WriteLine($"player {ExactNames.Player()}, sound service {ExactNames.SoundService()}");
        var clock = Stopwatch.StartNew();
        if (!w.Exact.Start()) { Console.WriteLine("no permission"); return 1; }
        Console.WriteLine($"listening after {clock.ElapsedMilliseconds} ms");
        Thread.Sleep(1500);
        string me = Environment.ProcessPath!;
        const string shell = "-NoProfile -Command \"Start-Sleep -m 700; [Media.SystemSounds]::Asterisk.Play(); Start-Sleep -m 1200\"";
        int right = 0, all = 0;
        void Try(string name, params (string Exe, string Arguments)[] programs)
        {
            var from = DateTime.Now;
            var started = programs.Select(x => Process.Start(new ProcessStartInfo(x.Exe, x.Arguments) { CreateNoWindow = true })!).ToList();
            foreach (var p in started) p.WaitForExit(15000);
            Thread.Sleep(1600);
            var heard = w.Since(from).Where(h => h.Kind == Kind.SystemSound).ToList();
            var answers = Answers.Make(heard, [], new Options(), w.Processes, x => x);
            bool ok = heard.Count > 0 && heard.All(h => h.Who != null && started.Any(p => p.Id == h.Who.Pid || p.Id == h.Who.ParentPid)) && answers.All(a => a.Certainty == Certainty.Sure || a.Certainty == Certainty.Probable && name.StartsWith("plays")) && (programs.Length == 1 || heard.Select(h => h.Who!.Pid).Distinct().Count() == programs.Length);
            all++;
            if (ok) right++;
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}: {string.Join(" | ", answers.Select(a => $"{a.Spoken.Who} {a.Spoken.What} x{a.Times}"))} [{string.Join(", ", heard.Select(h => $"{h.Who?.Exe}:{h.Who?.Pid}"))}] expected {string.Join(", ", started.Select(p => p.Id))}");
        }
        for (int i = 0; i < 3; i++) Try("beep of a new program", (me, "act beep"));
        Try("PowerShell", ("powershell.exe", shell));
        Try("two programs, one right after the other", (me, "act beep"), (me, "act later"));
        for (int i = 0; i < 2; i++) Try("plays it by itself as a sound of Windows", (me, "act once"));
        foreach (string name in new[] { "WhoDidThat", "WhoDidThat.Probe" })
            foreach (var p in Process.GetProcessesByName(name))
                using (p) try { if (p.Id != Environment.ProcessId) Console.WriteLine($"listener {p.Id}: {p.WorkingSet64 / 1048576} MB, {p.TotalProcessorTime.TotalMilliseconds:0} ms of processor in {clock.Elapsed.TotalSeconds:0} s"); } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Console.WriteLine($"listener {p.Id}: {p.WorkingSet64 / 1048576} MB"); }
        w.Exact.Dispose();
        Console.WriteLine($"{right} of {all} right; still running: {string.Join(", ", new[] { "WhoDidThat", "WhoDidThat.Probe" }.SelectMany(Process.GetProcessesByName).Where(p => p.Id != Environment.ProcessId).Select(p => p.Id))}");
        return right == all ? 0 : 1;
    }
}
