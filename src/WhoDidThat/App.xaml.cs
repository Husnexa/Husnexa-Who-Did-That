using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using WhoDidThat.Core;
using Forms = System.Windows.Forms;
using Pages = WhoDidThat.MainWindow.Page;

namespace WhoDidThat;

public partial class App : Application
{
    readonly Watcher _watcher = new(Options, () => Options.Save());
    Mutex? _one;
    Forms.NotifyIcon? _tray;
    MainWindow? _window;
    Card? _card;
    HwndSource? _keys;

    public static Options Options { get; } = Options.Load();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // A list and a few switches need no graphics card, and its driver would take over 100 MB all day.
        System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        Words.Use(Options.Language);
        int picture = Array.IndexOf(e.Args, "--picture");
        if (picture >= 0)
        {
            if (!e.Args.Contains("--dark")) Resources.MergedDictionaries[0] = new() { Source = new("Colors.Light.xaml", UriKind.Relative) };
            if (e.Args.Contains("--contrast")) Resources.MergedDictionaries[0] = Contrast();
            int said = Array.IndexOf(e.Args, "--language");
            if (said >= 0) Words.Use(e.Args[said + 1]);
            Examples.Picture(e.Args[picture + 1], e.Args.ElementAtOrDefault(picture + 2) ?? "answer", e.Args.Contains("--dark"), e.Args.Contains("--large"));
            Shutdown();
            return;
        }
        int after = Array.IndexOf(e.Args, "--after");
        if (after >= 0 && int.TryParse(e.Args.ElementAtOrDefault(after + 1), out int before)) WaitFor(before);
        if (e.Args.Contains("--with-windows")) { StartWithWindows(true); Shutdown(); return; }
        bool first = false;
        // A copy of another user in the same session, such as the administrator who runs the setup, may not touch it.
        try { _one = new Mutex(true, "WhoDidThat.OnlyOne", out first); } catch (UnauthorizedAccessException) { }
        if (e.Args.Contains("--exit") || !first)
        {
            if (!first) TellRunning(e.Args.Contains("--exit") ? EndMessage : KeyMessage);
            // It may have been ended without a chance to put things back.
            else if (Options.Blocked.Count > 0) _watcher.Lift();
            Shutdown();
            return;
        }
        _watcher.Sounds.Enabled = Options.Sounds || Options.WindowsSounds;
        // Whatever ends the app, nothing of the user's stays silent or hidden.
        AppDomain.CurrentDomain.UnhandledException += (_, _) => _watcher.Dispose();
        SessionEnding += (_, _) => _watcher.Dispose();
        _watcher.Start();
        _watcher.Happened += _ => Dispatcher.BeginInvoke(LookSoon);

        _tray = new() { Icon = TrayIcon(), Text = "Who Did That", Visible = true };
        FillMenu();
        _tray.MouseClick += (_, a) => { if (a.Button == Forms.MouseButtons.Left) Open(); };

        _keys = new(new HwndSourceParameters("WhoDidThat.Keys") { ParentWindow = -3 });
        _keys.AddHook((nint h, int m, nint w, nint l, ref bool done) => 
        {
            if (m == KeyMessage) { if (w == 1) (_card ??= new(_watcher)).Glance(UseColors); else Open(); done = true; }
            if (m == EndMessage) { End(); done = true; }
            return 0;
        });
        UseShortcut();
        // The colours or the text size of Windows were changed while the app is open.
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_window is not { IsVisible: true } && _card is not { IsVisible: true }) return;
            UseColors();
            _window?.UseTextSize();
        });
        if (!e.Args.Contains("--quiet")) Open(e.Args.Contains("--options") ? Pages.Options : Pages.List);
        Updates.Tidy(Environment.ProcessPath!);
        // Not in the first moments after Windows has started, when everything wants the network.
        var look = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        look.Tick += async (_, _) => { look.Interval = TimeSpan.FromHours(24); if (Options.Updates) await LookForUpdate(); };
        look.Start();
        // Waits for the end of a film, a game or a presentation.
        _tell.Tick += (_, _) => TellUpdate();
        _rest.Tick += (_, _) => Rest();
        _notes.Tick += (_, _) => LookAtNotes();
        _notes.Start();
    }

    // Windows does not call out for a notification that makes no sound, so its list is asked whether it has changed.
    readonly System.Windows.Threading.DispatcherTimer _notes = new() { Interval = TimeSpan.FromSeconds(2) };
    DateTime? _written;

    void LookAtNotes()
    {
        if (!Options.ShowUnknown || !Options.Notifications) return;
        var (before, now) = (_written, NotificationLog.LastWrite());
        _written = now;
        if (before != null && now != before && !NotificationLog.DoNotDisturb()) LookSoon();
    }

    bool _looking;

    /// <summary>A moment later, when Windows has written down the notification that belongs to a sound.</summary>
    async void LookSoon()
    {
        if (!Options.ShowUnknown || _looking) return;
        _looking = true;
        await Task.Delay(1200);
        _looking = false;
        // Whoever is looking at the app sees it in the list.
        if (Busy || _window is { IsActive: true }) return;
        (_card ??= new(_watcher)).ShowUnknown(UseColors);
    }

    public static Version Version { get; } = typeof(App).Assembly.GetName().Version is { } v ? new(v.Major, v.Minor, v.Build) : new();

    /// <summary>A newer version that can be put in place, or null.</summary>
    public Version? Newer { get; internal set; }

    /// <returns>False when the page could not be read.</returns>
    public async Task<bool> LookForUpdate()
    {
        Version? newest;
        try { newest = await new Updates().Newest(); }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or OperationCanceledException) { return false; }
        if (newest == null) return false;
        Newer = newest > Version ? newest : null;
        FillMenu();
        _tray!.Icon = TrayIcon(Newer != null);
        _tray.Text = Newer != null ? "Who Did That: " + Words.T("Update to {0}", Newer) : "Who Did That";
        _window?.ShowUpdate();
        TellUpdate();
        return true;
    }

    readonly System.Windows.Threading.DispatcherTimer _tell = new() { Interval = TimeSpan.FromMinutes(1) };

    /// <summary>The card comes up by itself for a new version, so nobody has to look for it.</summary>
    void TellUpdate()
    {
        _tell.Stop();
        if (Newer is not { } to || !Updates.ShouldTell(Options, to, DateTime.Now)) return;
        // Whoever is looking at the app has the button in view already.
        bool seen = _window is { IsActive: true };
        if (seen || !Busy)
        {
            if (seen || (_card ??= new(_watcher)).ShowNews(to, UseColors))
            {
                (Options.ToldVersion, Options.ToldOn) = (to.ToString(), DateTime.Now);
                Options.Save();
                return;
            }
        }
        _tell.Start();
    }

    /// <summary>A film, a game or a presentation fills the screen.</summary>
    static bool Busy => SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4;

    /// <returns>Null when the new version takes over, otherwise what went wrong.</returns>
    public async Task<string?> Update(IProgress<int> percent)
    {
        if (Newer is not { } to || Updating) return null;
        Updating = true;
        _window?.ShowUpdate();
        try { return await PutInPlace(to, percent); }
        finally { Updating = false; _window?.ShowUpdate(); }
    }

    /// <summary>One at a time, whichever window it was started from.</summary>
    public bool Updating { get; private set; }

    async Task<string?> PutInPlace(Version to, IProgress<int> percent)
    {
        string exe = Environment.ProcessPath!;
        try
        {
            string file = await new Updates().Fetch(to, Updates.IsInstalled(exe), percent);
            bool withWindows;
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) withWindows = k?.GetValue("Who Did That") != null;
            using var setup = Updates.Install(file, exe, withWindows, _window is { IsVisible: true });
            // The setup closes this app when it is ready. When it ends before that, it was refused or stopped.
            if (setup != null) { await setup.WaitForExitAsync(); return ""; }
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or OperationCanceledException or IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) { return e.Message; }
        End();
        return null;
    }

    static void WaitFor(int id)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(id); p.WaitForExit(15000); }
        catch (Exception x) when (x is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Who Did That";

    public static void StartWithWindows(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(RunName, $"\"{Environment.ProcessPath}\" --quiet"); else k.DeleteValue(RunName, false);
    }

    /// <summary>Asked from Windows for this one combination. Other keys are never seen.</summary>
    /// <returns>False when another program already has it.</returns>
    public bool UseShortcut()
    {
        UnregisterHotKey(_keys!.Handle, 1);
        ShortcutTaken = Options.Shortcut && !RegisterHotKey(_keys.Handle, 1, Common.Combination.Modifiers, Common.Combination.Key);
        return !ShortcutTaken;
    }

    /// <summary>Another program was faster.</summary>
    public bool ShortcutTaken { get; private set; }

    void FillMenu()
    {
        var menu = new Forms.ContextMenuStrip { RightToLeft = Words.IsRtl ? Forms.RightToLeft.Yes : Forms.RightToLeft.No };
        menu.Items.Add(Words.T("Who did that?"), null, (_, _) => Open());
        if (Newer != null) menu.Items.Add(Words.T("Update to {0}", Newer), null, (_, _) => Open(Pages.Options));
        menu.Items.Add(Words.T("Options"), null, (_, _) => Open(Pages.Options));
        menu.Items.Add(Words.T("Exit"), null, (_, _) => End());
        _tray!.ContextMenuStrip = menu;
    }

    /// <summary>Every text is read once when the card is made, so another language makes new windows.</summary>
    public void UseLanguage(string code)
    {
        Options.Language = code;
        Options.Save();
        Words.Use(code);
        FillMenu();
        var (window, card) = (_window, _card);
        (_window, _card) = (null, null);
        Dispatcher.BeginInvoke(() =>
        {
            UseColors();
            if (window?.Stands is { } spot) _spot = spot;
            window?.Discard();
            card?.Discard();
            Open(Pages.Options);
            _window!.ShowLanguage();
        });
    }

    public void OptionsChanged()
    {
        Options.Save();
        _watcher.Sounds.Enabled = Options.Sounds || Options.WindowsSounds;
    }

    string _colors = "";
    public bool IsDark => _colors == "Dark";

    /// <summary>Windows can change its colours at any time, so they are looked up each time the card opens.</summary>
    public void UseColors()
    {
        string now = SystemParameters.HighContrast ? "Contrast " + SystemColors.WindowColor + SystemColors.HighlightColor + SystemColors.WindowTextColor
            : Options.Theme is "Light" or "Dark" ? Options.Theme
            : Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 1 ? "Light" : "Dark";
        if (now == _colors) return;
        _colors = now;
        Resources.MergedDictionaries[0] = now.StartsWith("Contrast") ? Contrast() : new() { Source = new($"Colors.{now}.xaml", UriKind.Relative) };
        _window?.ShowColors();
    }

    /// <summary>In high contrast mode only the colours the user chose in Windows.</summary>
    public static ResourceDictionary Contrast()
    {
        var d = new ResourceDictionary();
        foreach (string k in new[] { "Bg", "Panel", "Raised", "AccentBg", "Knob" }) d[k] = SystemColors.WindowBrush;
        foreach (string k in new[] { "Text", "Text2", "Text3", "Line", "Edge", "Rim" }) d[k] = SystemColors.WindowTextBrush;
        foreach (string k in new[] { "AccentFill", "AccentHover", "Focus" }) d[k] = SystemColors.HighlightBrush;
        d["Accent"] = SystemColors.HotTrackBrush;
        d["OnAccent"] = SystemColors.HighlightTextBrush;
        return d;
    }

    MainWindow.Spot? _spot;
    readonly System.Windows.Threading.DispatcherTimer _rest = new() { Interval = TimeSpan.FromSeconds(20) };

    /// <summary>A closed window is given up after a moment, so the app is as light as before it was opened.</summary>
    void Rest()
    {
        _rest.Stop();
        if (_window is not { IsVisible: false } w || Updating) return;
        _spot = w.Stands;
        _window = null;
        w.Discard();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => GC.Collect(2, GCCollectionMode.Aggressive, true, true));
    }

    public void Open(Pages page = Pages.List, Answer? at = null)
    {
        UseColors();
        _card?.Away();
        _rest.Stop();
        if (_window == null)
        {
            _window = new(_watcher);
            if (_spot != null) _window.TakePlace(_spot);
            _window.IsVisibleChanged += (_, _) => { _rest.Stop(); if (_window is { IsVisible: false }) _rest.Start(); };
        }
        _window.ShowUpdate();
        _window.ShowNow(page, at);
    }

    /// <summary>Asks Windows for the permission that exact names need.</summary>
    /// <returns>Null when all is well, otherwise what to tell the user.</returns>
    public async Task<string?> AskExact()
    {
        if (_watcher.Exact.Asking) return null;
        bool on = await Task.Run(_watcher.Exact.Start);
        // Switched off again while Windows was asking.
        if (!Options.ExactNames) { _watcher.Exact.Stop(); return null; }
        if (on) return null;
        Options.ExactNames = false;
        OptionsChanged();
        _window?.ShowExact();
        return Words.T("Windows did not give the permission, so exact names stay off.");
    }

    /// <param name="news">With a dot, because a new version waits.</param>
    static System.Drawing.Icon TrayIcon(bool news = false)
    {
        using var file = GetResourceStream(new Uri("Assets/icon.ico", UriKind.Relative)).Stream;
        var plain = new System.Drawing.Icon(file, Forms.SystemInformation.SmallIconSize);
        if (!news) return plain;
        using var picture = plain.ToBitmap();
        using (var g = System.Drawing.Graphics.FromImage(picture))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float d = picture.Width * 0.5f, at = picture.Width - d - 0.5f;
            g.FillEllipse(System.Drawing.Brushes.White, at, 0, d, d);
            g.FillEllipse(System.Drawing.Brushes.OrangeRed, at + d * 0.14f, d * 0.14f, d * 0.72f, d * 0.72f);
        }
        plain.Dispose();
        return System.Drawing.Icon.FromHandle(picture.GetHicon());
    }

    /// <summary>Tells the copy that already runs to show itself or to end.</summary>
    static void TellRunning(int message)
    {
        nint other = FindWindowEx(-3, 0, null, "WhoDidThat.Keys");
        if (other == 0) return;
        GetWindowThreadProcessId(other, out int id);
        AllowSetForegroundWindow(id);
        PostMessage(other, message, 2, 0);
        if (message != EndMessage) return;
        try { using var p = System.Diagnostics.Process.GetProcessById(id); p.WaitForExit(5000); }
        catch (Exception x) when (x is ArgumentException or InvalidOperationException) { }
    }

    void End() { _tray!.Visible = false; _watcher.Dispose(); Shutdown(); }

    const int KeyMessage = 0x312, EndMessage = 0x8001;
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint FindWindowEx(nint parent, nint after, string? cls, string title);
    [DllImport("shell32")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32")] static extern bool PostMessage(nint h, int message, nint w, nint l);
    [DllImport("user32")] static extern int GetWindowThreadProcessId(nint h, out int id);
    [DllImport("user32")] static extern bool AllowSetForegroundWindow(int id);
    [DllImport("user32")] static extern bool RegisterHotKey(nint h, int id, uint modifiers, uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(nint h, int id);
}
