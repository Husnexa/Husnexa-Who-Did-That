using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WhoDidThat.Core;
using static WhoDidThat.Core.Words;

namespace WhoDidThat;

/// <summary>The app itself: everything that happened, the programs the user knows, what is blocked, and the options.</summary>
public partial class MainWindow : Window
{
    /// <summary>In the order of the menu on the side.</summary>
    public enum Page { List, Known, Blocked, Options }

    readonly Watcher? _watcher;
    readonly Lately _lately;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly ObservableCollection<Row> _rows = [];
    readonly TextBlock _idle = new() { Text = T("Switched off now, so what you tick below has no effect yet."), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new(0, 10, 0, 0) };
    readonly StackPanel _known = new() { Margin = new(0, 18, 0, 0) };
    TextBlock? _version;
    Button? _look;
    CheckBox? _exact;
    ComboBox? _language;
    bool _dropped, _asking, _placed;
    double _textSize = 1;

    /// <param name="watcher">Null shows invented examples, for pictures.</param>
    public MainWindow(Watcher? watcher)
    {
        _watcher = watcher;
        _lately = new(watcher);
        InitializeComponent();
        // Chinese, Japanese and Korean share characters that look different in each of them.
        if (Words.Language is "zh" or "ja" or "ko") Language = System.Windows.Markup.XmlLanguage.GetLanguage(Words.Language == "zh" ? "zh-CN" : Words.Language);
        if (IsRtl) Root.FlowDirection = FlowDirection.RightToLeft;
        Rows.ItemsSource = _rows;
        Maker.Text = T("Crafted by {0}", "M. Husnan");
        _timer.Tick += (_, _) => Fill();
        IsVisibleChanged += (_, _) => Run();
        StateChanged += (_, _) => Run();
        Label(T("Show the last"), Period);
        Choose(Period, T("Show the last"), "minutes", new[] { 5, 10, 30, 60 }.Select(m => (m, T("{0} min", m))), App.Options.Minutes, v => { App.Options.Minutes = v; Fill(); });
        BuildKnown();
        BuildOptions();
    }

    void Run() { _timer.IsEnabled = IsVisible && WindowState != WindowState.Minimized; if (_timer.IsEnabled) Fill(); }

    /// <param name="at">The answer the user came from, opened in the list.</param>
    public void ShowNow(Page page, Answer? at)
    {
        Turn(page);
        // A window that jumped to the front can have closed since, and is then told in other words.
        var row = at != null ? _rows.FirstOrDefault(r => r.Answer.Title == at.Title) ?? _rows.FirstOrDefault(r => r.Answer.Who == at.Who) : null;
        if (row != null) Rows.SelectedItem = row;
        if (!_placed || Lost || IsVisible && WindowState != WindowState.Minimized && Elsewhere) Place();
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (Elsewhere || Lost) Place();
        // Over the others once, and from then on a window like any other.
        Topmost = true;
        Activate();
        SetForegroundWindow(new WindowInteropHelper(this).Handle);
        Topmost = false;
        if (row != null) { Rows.ScrollIntoView(row); Rows.UpdateLayout(); }
        ((row != null ? Rows.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem : null) ?? (ListBoxItem)Nav.SelectedItem).Focus();
    }

    public void Turn(Page page) { if (Nav.SelectedIndex == (int)page) OnNav(this, null!); else Nav.SelectedIndex = (int)page; }

    void OnNav(object s, SelectionChangedEventArgs e)
    {
        // Ctrl and a click would leave no page at all.
        if (Nav.SelectedIndex < 0) { Nav.SelectedItem = e.RemovedItems[0]; return; }
        var page = (Page)Nav.SelectedIndex;
        ListPage.Visibility = Seen(page == Page.List);
        KnownPage.Visibility = Seen(page == Page.Known);
        BlockedPage.Visibility = Seen(page == Page.Blocked);
        OptionsPage.Visibility = Seen(page == Page.Options);
        if (page == Page.List) Fill();
        if (page == Page.Blocked) FillBlocked();
        if (page != Page.Known) return;
        // Start afresh each time, so a program installed since then is found.
        _installed = page == Page.Known ? Installed.AllSoon() : null;
        _find!.Text = "";
        _offers.Children.Clear();
        FillKnown();
    }

    static Visibility Seen(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A button in the taskbar only wakes a window where it is, which can be a screen the user is not looking at.</summary>
    bool Elsewhere => System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).EnsureHandle()).DeviceName != System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).DeviceName;

    /// <summary>The screen where it stood is no longer there.</summary>
    bool Lost
    {
        get
        {
            if (WindowState != WindowState.Normal || !GetWindowRect(new WindowInteropHelper(this).EnsureHandle(), out var r)) return false;
            // Enough of the title bar to take hold of.
            var bar = System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Top + 40);
            return !System.Windows.Forms.Screen.AllScreens.Any(s => System.Drawing.Rectangle.Intersect(s.WorkingArea, bar) is { Width: >= 120, Height: >= 20 });
        }
    }

    struct Edges { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] static extern bool GetWindowRect(nint h, out Edges r);

    /// <summary>Only its button there brings the window over. Moved by Alt + Tab or by itself it would lose the place the user gave it.</summary>
    static bool OnTaskbar
    {
        get
        {
            GetCursorPos(out var at);
            var name = new System.Text.StringBuilder(64);
            _ = GetClassName(GetAncestor(WindowFromPoint(at), 2), name, 64);
            return name.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
        }
    }

    [DllImport("user32")] static extern bool GetCursorPos(out System.Drawing.Point at);
    [DllImport("user32")] static extern nint WindowFromPoint(System.Drawing.Point at);
    [DllImport("user32")] static extern nint GetAncestor(nint h, int which);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(nint h, System.Text.StringBuilder name, int size);

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        Dispatcher.BeginInvoke(() => { if (IsVisible && !_asking && WindowState != WindowState.Minimized && OnTaskbar && Elsewhere) Place(); });
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ShowColors();
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook((nint h, int m, nint w, nint l, ref bool done) =>
        {
            // The taskbar button of an open window puts it away. From another screen the user wants to see it instead.
            if (m == 0x112 && (w & 0xFFF0) == 0xF020 && IsVisible && OnTaskbar && Elsewhere) { Place(); Activate(); done = true; }
            return 0;
        });
    }

    /// <summary>The title bar of Windows in the same dark or light as the app.</summary>
    public void ShowColors()
    {
        if (new WindowInteropHelper(this).Handle is not (not 0 and var h)) return;
        int dark = ((App)Application.Current).IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(h, 20, ref dark, 4);
    }

    /// <summary>In the middle of the screen with the mouse. A size the user chose stays.</summary>
    void Place()
    {
        bool full = WindowState == WindowState.Maximized;
        if (full) WindowState = WindowState.Normal;
        var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        nint h = new WindowInteropHelper(this).EnsureHandle();
        // Moved there first, because each screen can have a scale of its own.
        SetWindowPos(h, 0, area.Left + area.Width / 2, area.Top + area.Height / 2, 0, 0, 0x15);
        double scale = GetDpiForWindow(h) / 96.0;
        if (!_placed) Enlarge(_textSize = Common.TextSize, new Rect(0, 0, area.Width / scale, area.Height / scale));
        _placed = true;
        int wide = Math.Min(area.Width, (int)Math.Round(Width * scale)), high = Math.Min(area.Height, (int)Math.Round(Height * scale));
        SetWindowPos(h, 0, area.Left + (area.Width - wide) / 2, area.Top + (area.Height - high) / 2, wide, high, 0x14);
        if (full) WindowState = WindowState.Maximized;
    }

    /// <summary>The text size of Windows was changed while the app is open.</summary>
    public void UseTextSize()
    {
        if (!_placed || Common.TextSize == _textSize) return;
        _placed = false;
        Place();
    }

    /// <summary>Where the window stood and how big it was, for the next one.</summary>
    public sealed record Spot(Rect At, Size Least, WindowState State, Transform Scale, double TextSize);

    public Spot? Stands => _placed && !RestoreBounds.IsEmpty ? new(RestoreBounds, new(MinWidth, MinHeight), WindowState, Root.LayoutTransform, _textSize) : null;

    public void TakePlace(Spot s)
    {
        _placed = true;
        _textSize = s.TextSize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Root.LayoutTransform = s.Scale;
        (MinWidth, MinHeight) = (s.Least.Width, s.Least.Height);
        (Left, Top, Width, Height) = (s.At.Left, s.At.Top, s.At.Width, s.At.Height);
        if (s.State == WindowState.Maximized) WindowState = WindowState.Maximized;
    }

    public void ShowLanguage() { OptionsPage.UpdateLayout(); _language!.BringIntoView(); _language.Focus(); }

    /// <summary>Everything grows with the text size of Windows, as far as the screen has room for it.</summary>
    public void Enlarge(double size, Rect area)
    {
        size = Math.Max(1, Math.Min(size, Math.Min(area.Height / 540, area.Width / 700)));
        Root.LayoutTransform = new ScaleTransform(size, size);
        (MinWidth, MinHeight) = (Math.Min(640 * size, area.Width), Math.Min(480 * size, area.Height));
        (Width, Height) = (Math.Min(940 * size, area.Width), Math.Min(660 * size, area.Height));
    }

    [DllImport("user32")] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32")] static extern uint GetDpiForWindow(nint h);
    [DllImport("user32")] static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int high, uint flags);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(nint h, int what, ref int value, int size);

    /// <summary>Closing puts the window away. The app goes on watching beside the clock.</summary>
    protected override void OnClosing(CancelEventArgs e) { if (_dropped) return; e.Cancel = true; Hide(); }
    public void Discard() { _dropped = true; Close(); }

    /// <summary>A newer version shows itself as a button on the side and in the options.</summary>
    public void ShowUpdate()
    {
        var newer = ((App)Application.Current).Newer;
        UpdateButton.Visibility = Seen(newer != null);
        UpdateButton.Content = newer != null ? T("Update to {0}", newer) : "";
        UpdateButton.IsEnabled = _look!.IsEnabled = !((App)Application.Current).Updating;
        _look.Content = newer != null ? T("Update to {0}", newer) : T("Look now");
    }

    async void OnUpdate(object s, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        if (app.Updating) return;
        // The progress is written there.
        if (s == UpdateButton) { Turn(Page.Options); OptionsPage.UpdateLayout(); _version!.BringIntoView(); }
        if (app.Newer == null)
        {
            _look!.IsEnabled = false;
            Say(await app.LookForUpdate() ? app.Newer == null ? T("This is the newest version.") : T("Version {0} is here.", app.Newer) : T("GitHub could not be reached."));
            _look.IsEnabled = true;
            _look.Focus();
            return;
        }
        Say(T("Getting the new version. The app then starts again by itself."));
        if (await app.Update(new Progress<int>(p => _version!.Text = T("Version {0}", App.Version) + "\n" + Common.Getting(p))) is not { } wrong) return;
        Say("");
        Tell(T("The update did not work, so this version stays. {0}", wrong));
        _look!.Focus();

        void Say(string text)
        {
            _version!.Text = T("Version {0}", App.Version) + (text.Length > 0 ? "\n" + text : "");
            if (text.Length > 0) Common.ReadOut(_version, text);
        }
    }

    async void OnAllow(object s, RoutedEventArgs e) { AllowButton.IsEnabled = false; await AskExact(); AllowButton.IsEnabled = true; }

    async Task AskExact()
    {
        _asking = true;
        string? wrong = await ((App)Application.Current).AskExact();
        _asking = false;
        if (wrong != null) Tell(wrong);
        Fill();
    }

    /// <summary>The switch follows when the permission was refused.</summary>
    public void ShowExact() => _exact!.IsChecked = App.Options.ExactNames;

    void Fill()
    {
        if (ListPage.Visibility != Visibility.Visible) return;
        var o = App.Options;
        AllowButton.Visibility = Seen(_watcher != null && o.WindowsSounds && o.ExactNames && !_watcher.Exact.On);
        var answers = _lately.Read(TimeSpan.FromMinutes(o.Minutes));
        string? open = (Rows.SelectedItem as Row)?.Answer.Title;
        // Nothing moves under the mouse, or a click meant for one program would block another.
        bool hold = Rows.IsMouseOver && _rows.Count > 0;
        if (hold) foreach (var r in _rows) r.Take(answers.Find(a => a.Title == r.Answer.Title) ?? r.Answer);
        int more = hold ? answers.Count(a => _rows.All(r => r.Answer.Title != a.Title)) : 0;
        MoreButton.Visibility = more > 0 ? Visibility.Visible : Visibility.Hidden;
        MoreButton.Content = T("{0} new", more);
        for (int i = 0; i < answers.Count && !hold; i++)
        {
            int at = i;
            while (at < _rows.Count && _rows[at].Answer.Title != answers[i].Title) at++;
            if (at == _rows.Count) _rows.Insert(i, new(answers[i], _lately.IsBlocked));
            else { if (at != i) _rows.Move(at, i); _rows[i].Take(answers[i]); }
        }
        while (_rows.Count > answers.Count && !hold) _rows.RemoveAt(_rows.Count - 1);
        QuietWhy.Text = Common.WhyQuiet(_watcher != null, _lately);
        Quiet.Visibility = Seen(_rows.Count == 0);
        if (open != null && Rows.SelectedItem == null) Rows.SelectedItem = _rows.FirstOrDefault(r => r.Answer.Title == open);
        Detective.Sleep(_rows.Count == 0);
    }

    /// <summary>On the way to this button the mouse has left the list, so the new rows are in it already.</summary>
    void OnMore(object s, RoutedEventArgs e) { Fill(); if (_rows.Count > 0) Rows.ScrollIntoView(_rows[0]); }

    /// <summary>A second click on an open row closes it, as its arrow says.</summary>
    void OnRowDown(object s, System.Windows.Input.MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is Visual; d = VisualTreeHelper.GetParent(d))
        {
            if (d is Button or FrameworkElement { Name: "More" }) return;
            if (d is not ListBoxItem { IsSelected: true } row) continue;
            row.IsSelected = false;
            e.Handled = true;
            return;
        }
    }

    void OnKnow(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not Row row) return;
        Alerts.Set(App.Options, row.Answer, !Alerts.Knows(App.Options, row.Answer));
        Save();
        row.Take(row.Answer);
    }

    void OnBlock(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not Row { Answer.Block: { } b } row) return;
        _watcher?.Blocks.Set(b, !_lately.IsBlocked(b));
        row.Take(row.Answer);
        Common.ReadOut(Rows, row.Blocked ? b.Meaning : T("It is allowed again."));
    }

    void OnPage(object s, RoutedEventArgs e) { if (((FrameworkElement)s).DataContext is Row { Answer.SettingsPage: { } p }) Launch(p, ""); }
    void OnFolder(object s, RoutedEventArgs e) { if (((FrameworkElement)s).DataContext is Row { Answer.Program: { } p }) Launch("explorer.exe", $"/select,\"{p}\""); }
    void Launch(string what, string arguments) { if (Common.Launch(what, arguments) is { } wrong) Tell(wrong); }

    void Tell(string text)
    {
        _asking = true;
        MessageBox.Show(this, text, Title);
        _asking = false;
    }

    void BuildKnown()
    {
        var o = App.Options;
        Switch(T("Show the card when an unknown program does something"), T("The card comes up for a few seconds and leaves your work in front. Programs ticked below never bring it up."), o.ShowUnknown, v => { o.ShowUnknown = v; Idle(); }, Known);
        Label(T("The card stays for"), Known);
        Choose(Known, T("The card stays for"), "seconds", new[] { 3, 5, 6, 7, 10, 15, 30 }.Select(s => (s, T("{0} s", s))), o.CardSeconds, v => o.CardSeconds = v);
        _idle.SetResourceReference(ForegroundProperty, "Text");
        Known.Children.Add(_idle);
        Idle();
        void Idle() => _idle.Visibility = Seen(!o.ShowUnknown);
        BuildFind();
        Known.Children.Add(_known);
    }

    /// <summary>The checklist. Only the user ticks: offered are what happened lately, senders of notifications and the programs that are open.</summary>
    void FillKnown()
    {
        _known.Children.Clear();
        var o = App.Options;
        var names = new List<string>(o.Known.Order(StringComparer.CurrentCultureIgnoreCase));
        names.AddRange(_lately.Read(TimeSpan.FromMinutes(o.Minutes)).Where(a => a.Certainty is Certainty.Sure or Certainty.Probable).Select(a => a.Who));
        if (_watcher != null)
            names.AddRange(NotificationLog.Since(DateTime.Now.AddDays(-3), out _, o.WebsiteNames).Select(n => n.Site ?? _lately.NameOf(n.App)).Concat(OpenPrograms()).Order(StringComparer.CurrentCultureIgnoreCase));
        Quieter(T("Tick those that should never bring up the card. Only you tick here."), _known);
        foreach (string n in names.Distinct(StringComparer.OrdinalIgnoreCase))
            Switch(n, "", Alerts.Knows(o, n), v => Alerts.Set(o, n, v), _known).Style = (Style)FindResource("Tick");
    }

    readonly StackPanel _offers = new();
    TextBox? _find;
    Task<List<Installed.App>>? _installed;

    /// <summary>Anything can be put on the list: typed, picked from all programs, or by its file.</summary>
    void BuildFind()
    {
        Label(T("Add a program or website"), Known);
        ((TextBlock)Known.Children[^1]).Margin = new(0, 14, 0, 5);
        var box = new Grid();
        _find = new TextBox { Style = (Style)FindResource("Field") };
        System.Windows.Automation.AutomationProperties.SetName(_find, T("Add a program or website"));
        var hint = new TextBlock { Text = T("Type a name, such as Spotify or facebook.com"), IsHitTestVisible = false, Margin = new(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        hint.SetResourceReference(ForegroundProperty, "Text2");
        box.Children.Add(_find);
        box.Children.Add(hint);
        _find.TextChanged += (_, _) => { hint.Visibility = _find.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible; Offer(false); };
        _find.KeyDown += (_, e) => { if (e.Key == Key.Enter && _offers.Children.OfType<CheckBox>().FirstOrDefault() is { } first) { first.IsChecked = true; e.Handled = true; } };
        Known.Children.Add(box);
        Known.Children.Add(_offers);
        var row = new WrapPanel { Margin = new(0, 8, 0, 0) };
        var all = new Button { Content = T("All programs"), Style = (Style)FindResource("Pill"), Margin = new(0, 0, 7, 0) };
        bool open = false;
        all.Click += (_, _) => { open = !open || _find.Text.Length > 0; _find.Text = ""; Offer(open); };
        var file = new Button { Content = T("Choose a file"), Style = (Style)FindResource("Pill") };
        file.Click += OnAddKnown;
        row.Children.Add(all);
        row.Children.Add(file);
        Known.Children.Add(row);
    }

    async void Offer(bool all)
    {
        _offers.Children.Clear();
        string typed = _find!.Text.Trim();
        if (typed.Length == 0 && !all) return;
        var programs = await (_installed ??= Installed.AllSoon());
        // Typed on meanwhile: the newer call shows its own.
        if (typed != _find.Text.Trim()) return;
        _offers.Children.Clear();
        if (Alerts.Site(typed) is { } site) Add(site, [site]);
        foreach (var a in programs.Where(a => a.Name.Contains(typed, StringComparison.CurrentCultureIgnoreCase)).OrderBy(a => typed.Length > 0 && !a.Name.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase)).Take(all ? int.MaxValue : 6)) Add(a.Name, a.Names, a.Program);
        if (_offers.Children.Count > 0) return;
        var none = new TextBlock { Text = T("Nothing found. A website needs its full address, a program can be chosen by its file."), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new(0, 6, 0, 0) };
        none.SetResourceReference(ForegroundProperty, "Text2");
        _offers.Children.Add(none);

        void Add(string name, IEnumerable<string> names, string? program = null) => Switch(name, "", Alerts.Knows(App.Options, name), v =>
        {
            foreach (string n in names) Alerts.Set(App.Options, n, v, program);
            Dispatcher.BeginInvoke(() => { FillKnown(); if (all) return; _find.Text = ""; _find.Focus(); });
        }, _offers).Style = (Style)FindResource("Tick");
    }

    void OnAddKnown(object s, RoutedEventArgs e)
    {
        // The start menu holds shortcuts, which lead to the program.
        var pick = new OpenFileDialog { Title = T("Choose a file"), Filter = "*.exe, *.lnk|*.exe;*.lnk", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms) };
        _asking = true;
        bool chosen = pick.ShowDialog(this) == true;
        _asking = false;
        if (!chosen) return;
        Alerts.Set(App.Options, ProcessTable.NameOf(pick.FileName), true, pick.FileName);
        Save();
        FillKnown();
    }

    /// <summary>Programs with a window. The parts of Windows itself would only make the list long.</summary>
    List<string> OpenPrograms()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\";
        var found = new List<string>();
        foreach (var p in Process.GetProcesses())
            using (p)
                if (p.Id != Environment.ProcessId && p.MainWindowHandle != 0 && p.MainWindowTitle.Length > 0 && _watcher!.Processes.Find(p.Id) is { Path: { } path } who
                    && !path.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) found.Add(who.Name);
        return found;
    }

    /// <summary>Everything the user blocked, each with a switch that takes it back.</summary>
    void FillBlocked()
    {
        Blocked.Children.Clear();
        var all = _watcher?.Blocks.Listed ?? Examples.Blocked;
        if (all.Count == 0) Quieter(T("Nothing is blocked. What you block in the list can be allowed again here."), Blocked);
        foreach (var b in all)
        {
            TextBlock? note = null;
            // Also when it is switched off it says what it was.
            string name = b.Kind is BlockKind.Sound or BlockKind.WindowsSounds ? T("{0}: sound", b.Name) : b.Title.Length > 0 ? $"{b.Name}: {b.Title}" : T("{0}: window", b.Name);
            var row = new DockPanel();
            var remove = new Button { Content = T("Remove"), Style = (Style)FindResource("Pill"), VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(remove, $"{T("Remove")} {name}");
            remove.Click += (_, _) => { _watcher?.Blocks.Remove(b); FillBlocked(); ((ListBoxItem)Nav.SelectedItem).Focus(); };
            DockPanel.SetDock(remove, Dock.Right);
            var c = Switch(name, Now(), b.On, v => { _watcher?.Blocks.Set(b, v); note!.Text = Now(); }, row);
            // The switch comes first for the keyboard and stands left; the button keeps its place at the side.
            row.Children.Insert(0, remove);
            KeyboardNavigation.SetTabIndex(c, 0);
            KeyboardNavigation.SetTabIndex(remove, 1);
            KeyboardNavigation.SetTabNavigation(row, KeyboardNavigationMode.Local);
            Blocked.Children.Add(row);
            note = (TextBlock)((StackPanel)c.Content).Children[1];
            c.SetBinding(System.Windows.Automation.AutomationProperties.HelpTextProperty, new System.Windows.Data.Binding("Text") { Source = note });
            string Now() => b.On ? b.Meaning : T("It is allowed again.");
        }
    }

    void BuildOptions()
    {
        var o = App.Options;
        Head(T("Watch for"));
        Switch(T("Sounds of programs"), "", o.Sounds, v => o.Sounds = v);
        Switch(T("Sounds of Windows"), T("The answer can be a guess."), o.WindowsSounds, v => o.WindowsSounds = v);
        _exact = Switch(T("Exact names for sounds of Windows"), T("No guess, already at the first sound. Windows asks for your permission after each start of the app."), o.ExactNames, v =>
        {
            o.ExactNames = v;
            if (v) _ = AskExact(); else _watcher?.Exact.Stop();
        });
        Switch(T("Windows that flash and vanish"), "", o.VanishedWindows, v => o.VanishedWindows = v);
        Switch(T("Programs that jump to the front"), "", o.FocusTaken, v => o.FocusTaken = v);
        Switch(T("Windows and adverts that pop up"), "", o.Popups, v => o.Popups = v);
        Switch(T("Notifications"), T("Only app and time, never the message."), o.Notifications, v => o.Notifications = v);
        Switch(T("Website names"), T("Which site a browser notification came from. The message is still not read."), o.WebsiteNames, v => o.WebsiteNames = v);
        Head(T("App"));
        Label(T("Theme"), Switches);
        Choose(Switches, T("Theme"), "theme", [("", T("Like Windows")), ("Light", T("Light")), ("Dark", T("Dark"))], o.Theme, v => { o.Theme = v; ((App)Application.Current).UseColors(); });
        CheckBox? key = null;
        key = Switch(T("Show the last answer with {0}", Common.Shortcut), ((App)Application.Current).ShortcutTaken ? T("Another program already uses {0}.", Common.Shortcut) : "", o.Shortcut, v =>
        {
            o.Shortcut = v;
            if (((App)Application.Current).UseShortcut()) return;
            o.Shortcut = false;
            key!.IsChecked = false;
            Tell(T("Another program already uses {0}.", Common.Shortcut));
        });
        Label(T("Keys for the last answer"), Switches);
        Choose(Switches, T("Keys for the last answer"), "keys", Common.Combinations.Select(c => (c.Code, c.Text)), Common.Combination.Code, v =>
        {
            string was = o.Keys, wanted = Common.Combinations.First(c => c.Code == v).Text;
            o.Keys = v;
            bool taken = !((App)Application.Current).UseShortcut();
            if (taken) { o.Keys = was; ((App)Application.Current).UseShortcut(); }
            Dispatcher.BeginInvoke(() =>
            {
                Switches.Children.Clear();
                BuildOptions();
                Switches.UpdateLayout();
                Switches.Children.OfType<WrapPanel>().SelectMany(w => w.Children.OfType<RadioButton>()).FirstOrDefault(r => r.GroupName == "keys" && r.IsChecked == true)?.Focus();
                if (taken) Tell(T("Another program already uses {0}.", wanted));
            });
        });
        using (var k = Registry.CurrentUser.OpenSubKey(App.RunKey))
            Switch(T("Start with Windows"), "", k?.GetValue(App.RunName) != null, App.StartWithWindows);
        Switch(T("Look for updates"), T("Asks GitHub for the number of the newest version, after each start and once a day. Nothing else uses the internet."), o.Updates, v => o.Updates = v);
        var about = new DockPanel { Margin = new(0, 5, 0, 6) };
        _look = new Button { Style = (Style)FindResource("Pill"), VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
        _look.Click += OnUpdate;
        DockPanel.SetDock(_look, Dock.Right);
        about.Children.Add(_look);
        _version = new TextBlock { Text = T("Version {0}", App.Version), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _version.SetResourceReference(ForegroundProperty, "Text");
        about.Children.Add(_version);
        Switches.Children.Add(about);
        ShowUpdate();
        var pick = _language = new ComboBox { ItemsSource = Languages.Select(l => l.Name).ToList(), SelectedIndex = Array.FindIndex(Languages, l => l.Code == Words.Language), MinWidth = 120 };
        System.Windows.Automation.AutomationProperties.SetName(pick, T("Language"));
        // With the list open, the keys only go through it. The language changes when one is chosen.
        void Use() { if (Languages[pick.SelectedIndex].Code != Words.Language) ((App)Application.Current).UseLanguage(Languages[pick.SelectedIndex].Code); }
        pick.SelectionChanged += (_, _) => { if (!pick.IsDropDownOpen) Use(); };
        pick.DropDownClosed += (_, _) => Use();
        pick.PreviewKeyDown += (_, e) => { if (!pick.IsDropDownOpen && e.Key is (Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)) { pick.IsDropDownOpen = true; e.Handled = true; } };
        var line = new DockPanel { Margin = new(0, 5, 0, 0) };
        DockPanel.SetDock(pick, Dock.Right);
        line.Children.Add(pick);
        var label = new TextBlock { Text = T("Language"), VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(ForegroundProperty, "Text");
        line.Children.Add(label);
        Switches.Children.Add(line);
    }

    void Choose<V>(Panel into, string name, string group, IEnumerable<(V Value, string Text)> all, V now, Action<V> set)
    {
        var row = new WrapPanel();
        foreach (var (value, text) in all)
        {
            var c = new RadioButton { Content = text, IsChecked = Equals(value, now), GroupName = group, Style = (Style)FindResource("Choice") };
            System.Windows.Automation.AutomationProperties.SetName(c, $"{name} {text}");
            c.Checked += (_, _) => { set(value); Save(); };
            row.Children.Add(c);
        }
        into.Children.Add(row);
    }

    void Label(string text, Panel into)
    {
        var t = new TextBlock { Text = text, Margin = new(0, 5, 0, 5) };
        t.SetResourceReference(ForegroundProperty, "Text");
        into.Children.Add(t);
    }

    static void Quieter(string text, Panel into)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new(0, 0, 0, 6) };
        t.SetResourceReference(ForegroundProperty, "Text2");
        into.Children.Add(t);
    }

    void Head(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new(0, Switches.Children.Count < 2 ? 0 : 20, 0, 4) };
        System.Windows.Automation.AutomationProperties.SetHeadingLevel(t, System.Windows.Automation.AutomationHeadingLevel.Level2);
        t.SetResourceReference(ForegroundProperty, "Accent");
        Switches.Children.Add(t);
    }

    CheckBox Switch(string text, string note, bool on, Action<bool> set, Panel? into = null)
    {
        var words = new StackPanel();
        words.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        if (note.Length > 0)
        {
            var t = new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            t.SetResourceReference(ForegroundProperty, "Text2");
            words.Children.Add(t);
        }
        var c = new CheckBox { Content = words, IsChecked = on, Style = (Style)FindResource("Toggle") };
        System.Windows.Automation.AutomationProperties.SetName(c, text);
        System.Windows.Automation.AutomationProperties.SetHelpText(c, note);
        // Not Click: a screen reader switches without one.
        c.Checked += (_, _) => { set(true); Save(); };
        c.Unchecked += (_, _) => { set(false); Save(); };
        (into ?? Switches).Children.Add(c);
        return c;
    }

    static void Save() => ((App)Application.Current).OptionsChanged();
}
