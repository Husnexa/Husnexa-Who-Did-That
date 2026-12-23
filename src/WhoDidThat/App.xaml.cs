using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using WhoDidThat.Core;
using Forms = System.Windows.Forms;

namespace WhoDidThat;

public partial class App : Application
{
    readonly Watcher _watcher = new(Options, () => Options.Save());
    Mutex? _one;
    Forms.NotifyIcon? _tray;
    MainWindow? _window;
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
        _one = new Mutex(true, "WhoDidThat.OnlyOne", out bool first);
        if (e.Args.Contains("--exit") || !first)
        {
            if (!first) TellRunning(e.Args.Contains("--exit") ? EndMessage : KeyMessage);
            // It may have been ended without a chance to put things back.
            else if (Options.Blocked.Count > 0) _watcher.Lift();
            Shutdown();
            return;
        }
        _watcher.Sounds.Enabled = Options.Sounds || Options.WindowsSounds;
        _watcher.Start();
        _watcher.Happened += _ => Dispatcher.BeginInvoke(LookSoon);

        _tray = new() { Icon = TrayIcon(), Text = "Who Did That", Visible = true };
        FillMenu();
        _tray.MouseClick += (_, a) => { if (a.Button == Forms.MouseButtons.Left) Open(); };

        _keys = new(new HwndSourceParameters("WhoDidThat.Keys") { ParentWindow = -3 });
        _keys.AddHook((nint h, int m, nint w, nint l, ref bool done) => 
        {
            if (m == KeyMessage) { Open(glance: w == 1); done = true; }
            if (m == EndMessage) { End(); done = true; }
            return 0;
        });
        UseShortcut();
        if (!e.Args.Contains("--quiet")) Open(e.Args.Contains("--options"));
        Updates.Tidy(Environment.ProcessPath!);
        // Not in the first moments after Windows has started, when everything wants the network.
        var look = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        look.Tick += async (_, _) => { look.Interval = TimeSpan.FromHours(24); if (Options.Updates) await LookForUpdate(); };
        look.Start();
    }

    bool _looking;

    /// <summary>A moment later, when Windows has written down the notification that belongs to a sound.</summary>
    async void LookSoon()
    {
        if (!Options.ShowUnknown || _looking) return;
        _looking = true;
        await Task.Delay(1200);
        _looking = false;
        // Not over a film, a game or a presentation.
        if (SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4) return;
        _window ??= new MainWindow(_watcher);
        _window.ShowUnknown(UseColors);
    }

    public static Version Version { get; } = typeof(App).Assembly.GetName().Version is { } v ? new(v.Major, v.Minor, v.Build) : new();

    /// <summary>A newer version that can be put in place, or null.</summary>
    public Version? Newer { get; private set; }

    /// <returns>False when the page could not be read.</returns>
    public async Task<bool> LookForUpdate()
    {
        Version? newest;
        try { newest = await new Updates().Newest(); }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or OperationCanceledException) { return false; }
        if (newest == null) return false;
        Newer = newest > Version ? newest : null;
        FillMenu();
        _window?.ShowUpdate();
        return true;
    }

    /// <returns>Null when the new version takes over, otherwise what went wrong.</returns>
    public async Task<string?> Update()
    {
        if (Newer is not { } to) return null;
        string exe = Environment.ProcessPath!;
        try
        {
            string file = await new Updates().Fetch(to, Updates.IsInstalled(exe));
            bool withWindows;
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) withWindows = k?.GetValue("Who Did That") != null;
            using var setup = Updates.Install(file, exe, withWindows);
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

    /// <summary>Ctrl + Alt + W, asked from Windows for this one combination. Other keys are never seen.</summary>
    /// <returns>False when another program already has it.</returns>
    public bool UseShortcut()
    {
        UnregisterHotKey(_keys!.Handle, 1);
        return !Options.Shortcut || RegisterHotKey(_keys.Handle, 1, 0x4003, 0x57);
    }

    void FillMenu()
    {
        var menu = new Forms.ContextMenuStrip { RightToLeft = Words.IsRtl ? Forms.RightToLeft.Yes : Forms.RightToLeft.No };
        menu.Items.Add(Words.T("Who did that?"), null, (_, _) => Open());
        if (Newer != null) menu.Items.Add(Words.T("Update to {0}", Newer), null, (_, _) => Open(true));
        menu.Items.Add(Words.T("Options"), null, (_, _) => Open(true));
        menu.Items.Add(Words.T("Exit"), null, (_, _) => End());
        _tray!.ContextMenuStrip = menu;
    }

    /// <summary>Every text is read once when the card is made, so another language makes a new card.</summary>
    public void UseLanguage(string code)
    {
        Options.Language = code;
        Options.Save();
        Words.Use(code);
        FillMenu();
        var old = _window;
        _window = null;
        Dispatcher.BeginInvoke(() => { old?.Discard(); Open(true); });
    }

    public void OptionsChanged()
    {
        Options.Save();
        _watcher.Sounds.Enabled = Options.Sounds || Options.WindowsSounds;
    }

    string _colors = "";

    /// <summary>Windows can change its colours at any time, so they are looked up each time the card opens.</summary>
    public void UseColors()
    {
        string now = SystemParameters.HighContrast ? "Contrast " + SystemColors.WindowColor + SystemColors.HighlightColor + SystemColors.WindowTextColor
            : Options.Theme is "Light" or "Dark" ? Options.Theme
            : Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 1 ? "Light" : "Dark";
        if (now == _colors) return;
        _colors = now;
        Resources.MergedDictionaries[0] = now.StartsWith("Contrast") ? Contrast() : new() { Source = new($"Colors.{now}.xaml", UriKind.Relative) };
    }

    /// <summary>In high contrast mode only the colours the user chose in Windows.</summary>
    public static ResourceDictionary Contrast()
    {
        var d = new ResourceDictionary();
        foreach (string k in new[] { "Bg", "Panel", "Raised", "AccentBg", "Knob" }) d[k] = SystemColors.WindowBrush;
        foreach (string k in new[] { "Text", "Text2", "Text3", "Line", "Edge", "Rim" }) d[k] = SystemColors.WindowTextBrush;
        foreach (string k in new[] { "AccentFill", "AccentHover" }) d[k] = SystemColors.HighlightBrush;
        d["Accent"] = SystemColors.HotTrackBrush;
        d["OnAccent"] = SystemColors.HighlightTextBrush;
        return d;
    }

    void Open(bool options = false, bool glance = false)
    {
        UseColors();
        _window ??= new MainWindow(_watcher);
        _window.ShowNow(options, glance);
    }

    static System.Drawing.Icon TrayIcon()
    {
        using var file = GetResourceStream(new Uri("Assets/icon.ico", UriKind.Relative)).Stream;
        return new(file, Forms.SystemInformation.SmallIconSize);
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
