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
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WhoDidThat.Core;
using static WhoDidThat.Core.Words;

namespace WhoDidThat;

public partial class MainWindow : Window
{
    public sealed class Row(Answer answer, Func<Block?, bool> isOn) : INotifyPropertyChanged
    {
        public Answer Answer { get; private set; } = answer;
        public string Who => Answer.Who;
        public string Did => Answer.DidOften;
        public string When => Short(DateTime.Now - Answer.Time);
        /// <summary>What a screen reader says for the row.</summary>
        public string Spoken => $"{Who}, {Did}, {When}";
        public ImageSource? Icon { get; } = IconOf(answer.Program);
        public string Glyph => Answer.Kind switch { Kind.Sound or Kind.SystemSound => "\uE767", Kind.Notification => "\uEA8F", _ => "\uE737" };
        public Brush Tint => Answer.Kind switch { Kind.Sound or Kind.SystemSound => Cyan, Kind.Notification => Indigo, Kind.WindowVanished => Steel, _ => Blue };
        public bool Blocked => isOn(Answer.Block);
        public string BlockName => Blocked ? T("Undo") : T("Block");
        public string Meaning => Blocked ? Answer.Block!.Meaning : "";
        public string KnowName => KnowText(Answer);
        public Visibility HasKnow => Show(CanKnow(Answer));
        public Visibility HasBlock => Show(Answer.Block != null);
        public Visibility HasMeaning => Show(Blocked);
        public string PageName => Answers.PageName(Answer.SettingsPage);
        public Visibility HasIcon => Show(Icon != null);
        public Visibility NoIcon => Show(Icon == null);
        public Visibility HasReason => Show(Answer.Reason.Length > 0);
        public Visibility HasStop => Show(Answer.HowToStop.Length > 0);
        public Visibility HasPage => Show(Answer.SettingsPage != null);
        public Visibility HasProgram => Show(Answer.Program != null);
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Take(Answer a) { Answer = a; PropertyChanged?.Invoke(this, new("")); }
        static Visibility Show(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
    }

    const string Shortcut = "Ctrl + Alt + W";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Who Did That";
    static readonly Brush Blue = Paint("#0A63D6"), Cyan = Paint("#007AA8"), Steel = Paint("#56616F"), Indigo = Paint("#3F4FC2");
    static readonly Dictionary<string, ImageSource?> Icons = [];
    readonly Watcher? _watcher;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Dictionary<string, string> _names = [];
    readonly ObservableCollection<Row> _rows = [];
    readonly TranslateTransform Hop = new();
    bool _asking, _dropped, _explained;
    List<Note> _notes = [];
    bool _unread;
    Answer? _said, _wanted;
    long _shown;
    bool _stays;

    /// <param name="watcher">Null shows invented examples, for pictures.</param>
    public MainWindow(Watcher? watcher)
    {
        _watcher = watcher;
        InitializeComponent();
        if (IsRtl) Talk.FlowDirection = FlowDirection.RightToLeft;
        Rows.ItemsSource = _rows;
        Detective.RenderTransform = Hop;
        _timer.Tick += (_, _) => Fill();
        IsVisibleChanged += (_, _) => _timer.IsEnabled = IsVisible;
        Deactivated += (_, _) => LostFront();
        _leave.Tick += (_, _) => { if (IsMouseOver || IsActive || _asking) return; _leave.Stop(); Away(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Away(); e.Handled = true; } };
        BuildOptions();
        Maker.Text = T("Crafted by {0}", "M. Husnan");
    }

    public enum Page { Answer, List, Options }

    /// <summary>The detective hops up, on the screen where the mouse is.</summary>
    /// <param name="glance">For the keys: a look that ends with a click elsewhere or the keys again. Opened from an icon it stays, like any app.</param>
    public void ShowNow(bool options, bool glance)
    {
        bool open = IsVisible && WindowState != WindowState.Minimized;
        if (glance && open && IsActive) { Away(); return; }
        _stays = !glance || open && _stays;
        _shown = Environment.TickCount64;
        _leave.Stop();
        Topmost = true;
        if (open)
        {
            ShowInTaskbar = true;
            if (_stays && AnswerPage.IsVisible) Turn(Page.List);
            if (Elsewhere) Place(glance);
            if (options) Turn(Page.Options);
            Front();
            return;
        }
        _said = null;
        Turn(options ? Page.Options : glance ? Page.Answer : Page.List);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ShowInTaskbar = true;
        Place(glance);
        Hopping();
        Show();
        WindowState = WindowState.Normal;
        Front();
    }

    void Hopping()
    {
        if (SystemParameters.ClientAreaAnimation)
        {
            Hop.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(115, 0, TimeSpan.FromMilliseconds(340)) { EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } });
            Bubble.BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames
            {
                KeyFrames = { new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)), new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(130))), new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(280))) },
            });
        }
    }

    readonly Alerts _alerts = new(App.Options);
    readonly DispatcherTimer _leave = new() { Interval = TimeSpan.FromSeconds(10) };

    /// <summary>Comes up by itself for a few seconds when it was a program the user does not know. The work in front stays in front.</summary>
    public void ShowUnknown(Action colors)
    {
        if (IsVisible || _watcher == null) return;
        if (_alerts.Next(Now(20), DateTime.Now, ProgramInFront()) is not { } a) return;
        colors();
        _stays = false;
        Topmost = true;
        _said = null;
        _wanted = a;
        Turn(Page.Answer);
        _wanted = null;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ShowInTaskbar = ShowActivated = false;
        Place(true);
        Hopping();
        Show();
        ShowActivated = true;
        _leave.Start();
    }

    List<Answer> Now(int seconds)
    {
        var o = App.Options;
        var from = DateTime.Now.AddSeconds(-seconds);
        var notes = o.Notifications || o.WindowsSounds ? NotificationLog.Since(from, out _, o.WebsiteNames) : [];
        return Answers.Make(_watcher!.Since(from), notes, o, _watcher.Processes, NameOf).Where(a => a.Kind != Kind.Sound || !IsBlocked(a.Block)).ToList();
    }

    string? ProgramInFront()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
        return _watcher!.Processes.Find(pid)?.Path;
    }

    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern int GetWindowThreadProcessId(nint h, out int pid);

    void Front()
    {
        Activate();
        SetForegroundWindow(new WindowInteropHelper(this).Handle);
    }

    /// <summary>A button in the taskbar only wakes a window where it is, which can be a screen the user is not looking at.</summary>
    bool Elsewhere => IsVisible && WindowState != WindowState.Minimized
        && System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).DeviceName != System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).DeviceName;

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        Dispatcher.BeginInvoke(() => { if (_stays && !_asking && Elsewhere) Place(false); });
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook((nint h, int m, nint w, nint l, ref bool done) =>
        {
            // The taskbar button of an open window puts it away. From another screen the user wants to see it instead.
            if (m == 0x112 && (w & 0xFFF0) == 0xF020 && _stays && Elsewhere) { Place(false); Front(); done = true; }
            return 0;
        });
    }

    void OnDrag(object s, MouseButtonEventArgs e) { if (_stays && e.ButtonState == MouseButtonState.Pressed) DragMove(); }

    /// <summary>On the screen with the mouse: in the middle, or for the keys in the corner beside the clock.</summary>
    void Place(bool corner)
    {
        var mouse = System.Windows.Forms.Cursor.Position;
        var area = System.Windows.Forms.Screen.FromPoint(mouse).WorkingArea;
        nint h = new WindowInteropHelper(this).EnsureHandle();
        // Moved there first, because each screen can have a scale of its own.
        SetWindowPos(h, 0, area.Left + area.Width / 2, area.Top + area.Height / 2, 0, 0, 0x15);
        double scale = GetDpiForWindow(h) / 96.0;
        Enlarge(TextSize, new Rect(0, 0, area.Width / scale, area.Height / scale));
        int wide = (int)Math.Round(Width * scale), high = (int)Math.Round(Height * scale);
        Detective.Margin = new Thickness(0, 0, 27, corner ? -7 : 0);
        BigPage.MinHeight = corner ? 0 : Math.Min(420, Height * 400 / Width - 150);
        int left = corner ? area.Right - wide : area.Left + (area.Width - wide) / 2;
        int top = corner ? area.Bottom - high : area.Top + (area.Height - high) / 2;
        SetWindowPos(h, 0, left, top, wide, high, 0x14);
    }

    /// <summary>The menu or the setup that was clicked closes just after the card came. That is no click elsewhere.</summary>
    void LostFront()
    {
        if (_asking || !IsVisible) return;
        if (Environment.TickCount64 - _shown < 1000) return;
        if (_stays) Topmost = false; else Away();
    }

    [DllImport("user32")] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32")] static extern uint GetDpiForWindow(nint h);
    [DllImport("user32")] static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int high, uint flags);

    /// <summary>The text size chosen in the accessibility settings of Windows, 1 to 2.25.</summary>
    static double TextSize => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Accessibility", "TextScaleFactor", 100) is int percent ? Math.Clamp(percent / 100.0, 1, 2.25) : 1;

    /// <summary>The whole card grows with the text, as far as the screen has room for it.</summary>
    public void Enlarge(double size, Rect area)
    {
        size = Math.Max(1, Math.Min(size, Math.Min(area.Height / 500, area.Width / 400)));
        Root.LayoutTransform = new ScaleTransform(size, size);
        Width = 400 * size;
        Height = Math.Min(750 * size, area.Height);
    }

    void Away() { _leave.Stop(); if (IsVisible) Hide(); }

    protected override void OnClosing(CancelEventArgs e) { if (_dropped) return; e.Cancel = true; Away(); }

    public void Discard() { _dropped = _asking = true; Close(); }

    void OnClose(object s, RoutedEventArgs e) => Away();
    void OnGear(object s, RoutedEventArgs e) => Turn(OptionsPage.IsVisible ? Page.List : Page.Options);
    void OnEarlier(object s, RoutedEventArgs e) => Turn(Page.List);

    /// <summary>The first press explains what to do, the second opens the page of Windows.</summary>
    void OnStop(object s, RoutedEventArgs e)
    {
        if (_said is not { } a) return;
        if (_explained) { if (a.SettingsPage != null) Launch(a.SettingsPage, ""); return; }
        Explain();
    }

    TextBlock? _version;
    Button? _look;
    bool _fetching;

    /// <summary>A newer version shows itself as a button on the card and in the options, never as a popup.</summary>
    public void ShowUpdate()
    {
        var newer = (Application.Current as App)?.Newer;
        UpdateButton.Visibility = newer != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton.Content = newer != null ? T("Update to {0}", newer) : "";
        _look!.Content = newer != null ? T("Update to {0}", newer) : T("Look now");
    }

    async void OnUpdate(object s, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        if (_fetching) return;
        _fetching = true;
        _look!.IsEnabled = UpdateButton.IsEnabled = false;
        if (app.Newer == null) Say(await app.LookForUpdate() ? app.Newer == null ? T("This is the newest version.") : "" : T("GitHub could not be reached."));
        else
        {
            Say(T("Getting the new version. The app then starts again by itself."));
            if (AnswerPage.IsVisible) { SaysStop.Text = _version!.Text; SaysStop.Visibility = Visibility.Visible; ReadOut(); }
            if (await app.Update() is { } wrong)
            {
                Say("");
                Tell(T("The update did not work, so this version stays. {0}", wrong));
            }
        }
        _look.IsEnabled = UpdateButton.IsEnabled = true;
        _fetching = false;

        void Say(string text) => _version!.Text = T("Version {0}", App.Version) + (text.Length > 0 ? "\n" + text : "");
    }

    async void OnAllow(object s, RoutedEventArgs e) => await AskExact();

    CheckBox? _exact;

    /// <summary>Windows asks the user, which takes as long as it takes. The card stays open meanwhile.</summary>
    async Task AskExact()
    {
        if (_watcher is not { } w || w.Exact.Asking) return;
        AllowButton.IsEnabled = false;
        _asking = true;
        bool on = await Task.Run(w.Exact.Start);
        _asking = false;
        AllowButton.IsEnabled = true;
        // Switched off again while Windows was asking.
        if (!App.Options.ExactNames) { w.Exact.Stop(); return; }
        if (!on)
        {
            _exact!.IsChecked = false;
            Tell(T("Windows did not give the permission, so exact names stay off."));
        }
        Fill();
    }

    bool IsBlocked(Block? b) => b != null && _watcher?.Blocks.IsOn(b) == true;

    void OnBlockSaid(object s, RoutedEventArgs e)
    {
        if (_said?.Block is not { } b) return;
        bool on = !IsBlocked(b);
        _watcher?.Blocks.Set(b, on);
        SaysStop.Text = on ? b.Meaning : T("It is allowed again.");
        SaysStop.Visibility = Visibility.Visible;
        _explained = false;
        StopButton.Content = T("Stop it");
        StopButton.Visibility = !on && _said.HowToStop.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        BlockButton.Content = on ? T("Undo") : T("Block");
        ReadOut();
    }

    static string KnowText(Answer a) => Alerts.Knows(App.Options, a.Who) ? "\u2713 " + T("Known") : T("I know it");
    static bool CanKnow(Answer a) => App.Options.ShowUnknown && a.Certainty is Certainty.Sure or Certainty.Probable;

    void OnKnowSaid(object s, RoutedEventArgs e)
    {
        if (_said is not { } a) return;
        bool known = !Alerts.Knows(App.Options, a.Who);
        Alerts.Set(App.Options, a.Who, known);
        Save();
        KnowButton.Content = KnowText(a);
        SaysStop.Text = known ? T("{0} no longer brings up the card. The list still shows it.", a.Who) : "";
        SaysStop.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
        ReadOut();
    }

    void OnKnow(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not Row row) return;
        Alerts.Set(App.Options, row.Answer.Who, !Alerts.Knows(App.Options, row.Answer.Who));
        Save();
        row.Take(row.Answer);
    }

    readonly StackPanel _known = new();

    /// <summary>The checklist. Only the user ticks: offered are what happened lately, senders of notifications and the programs that are open.</summary>
    void FillKnown()
    {
        _known.Children.Clear();
        var o = App.Options;
        var names = new List<string>(o.Known.Order(StringComparer.CurrentCultureIgnoreCase));
        if (_watcher == null) names.AddRange(Examples.List.Where(a => a.Certainty == Certainty.Sure).Select(a => a.Who));
        else
        {
            names.AddRange(Now(o.Minutes * 60).Where(a => a.Certainty is Certainty.Sure or Certainty.Probable).Select(a => a.Who));
            names.AddRange(NotificationLog.Since(DateTime.Now.AddDays(-3), out _, o.WebsiteNames).Select(n => n.Site ?? NameOf(n.App)).Concat(OpenPrograms()).Order(StringComparer.CurrentCultureIgnoreCase));
        }
        Label(T("Programs you know"), _known);
        var note = new TextBlock { Text = T("Tick those that should never bring up the card. Only you tick here."), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new(0, -4, 0, 4) };
        note.SetResourceReference(ForegroundProperty, "Text2");
        _known.Children.Add(note);
        foreach (string n in names.Distinct(StringComparer.OrdinalIgnoreCase))
            Switch(n, "", Alerts.Knows(o, n), v => Alerts.Set(o, n, v), _known).Style = (Style)Resources["Tick"];
    }

    readonly StackPanel _offers = new();
    TextBox? _find;
    List<Installed.App>? _installed;

    /// <summary>Anything can be put on the list: typed, picked from all programs, or by its file.</summary>
    void BuildFind()
    {
        Label(T("Add a program or website"));
        var box = new Grid();
        _find = new TextBox { Style = (Style)Resources["Field"] };
        System.Windows.Automation.AutomationProperties.SetName(_find, T("Add a program or website"));
        var hint = new TextBlock { Text = T("Type a name, such as Spotify or facebook.com"), IsHitTestVisible = false, Margin = new(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        hint.SetResourceReference(ForegroundProperty, "Text2");
        box.Children.Add(_find);
        box.Children.Add(hint);
        _find.TextChanged += (_, _) => { hint.Visibility = _find.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible; Offer(false); };
        _find.KeyDown += (_, e) => { if (e.Key == Key.Enter && _offers.Children.OfType<CheckBox>().FirstOrDefault() is { } first) { first.IsChecked = true; e.Handled = true; } };
        Switches.Children.Add(box);
        Switches.Children.Add(_offers);
        var row = new WrapPanel { Margin = new(0, 8, 0, 0) };
        var all = new Button { Content = T("All programs"), Style = (Style)Resources["Pill"], Margin = new(0, 0, 7, 0) };
        bool open = false;
        all.Click += (_, _) => { open = !open || _find.Text.Length > 0; _find.Text = ""; Offer(open); };
        var file = new Button { Content = T("Choose a file"), Style = (Style)Resources["Pill"] };
        file.Click += OnAddKnown;
        row.Children.Add(all);
        row.Children.Add(file);
        Switches.Children.Add(row);
    }

    void Offer(bool all)
    {
        _offers.Children.Clear();
        string typed = _find!.Text.Trim();
        if (typed.Length == 0 && !all) return;
        _installed ??= Installed.All();
        if (Alerts.Site(typed) is { } site) Add(site, [site]);
        foreach (var a in _installed.Where(a => a.Name.Contains(typed, StringComparison.CurrentCultureIgnoreCase)).OrderBy(a => typed.Length > 0 && !a.Name.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase)).Take(all ? int.MaxValue : 6)) Add(a.Name, a.Names);
        if (_offers.Children.Count > 0) return;
        var none = new TextBlock { Text = T("Nothing found. A website needs its full address, a program can be chosen by its file."), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new(0, 6, 0, 0) };
        none.SetResourceReference(ForegroundProperty, "Text2");
        _offers.Children.Add(none);

        void Add(string name, IEnumerable<string> names) => Switch(name, "", Alerts.Knows(App.Options, name), v =>
        {
            foreach (string n in names) Alerts.Set(App.Options, n, v);
            Dispatcher.BeginInvoke(() => { FillKnown(); if (!all) _find.Text = ""; });
        }, _offers).Style = (Style)Resources["Tick"];
    }

    void OnAddKnown(object s, RoutedEventArgs e)
    {
        // The start menu holds shortcuts, which lead to the program.
        var pick = new OpenFileDialog { Title = T("Choose a file"), Filter = "*.exe, *.lnk|*.exe;*.lnk", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms) };
        _asking = true;
        bool chosen = pick.ShowDialog(this) == true;
        _asking = false;
        if (!chosen) return;
        Alerts.Set(App.Options, ProcessTable.NameOf(pick.FileName), true);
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

    void OnBlock(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not Row { Answer.Block: { } b } row) return;
        _watcher?.Blocks.Set(b, !IsBlocked(b));
        row.Take(row.Answer);
    }

    void ReadOut() => System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(SaysStop)?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);

    public void Explain()
    {
        _explained = true;
        SaysStop.Text = $"{_said!.HowToStop}";
        SaysStop.Visibility = Visibility.Visible;
        StopButton.Content = Answers.PageName(_said.SettingsPage);
        StopButton.Visibility = _said.SettingsPage != null ? Visibility.Visible : Visibility.Collapsed;
        ReadOut();
    }

    public void Turn(Page page)
    {
        bool options = page == Page.Options;
        AnswerPage.Visibility = page == Page.Answer ? Visibility.Visible : Visibility.Collapsed;
        BigPage.Visibility = page == Page.Answer ? Visibility.Collapsed : Visibility.Visible;
        Rows.Visibility = page == Page.List ? Visibility.Visible : Visibility.Collapsed;
        OptionsPage.Visibility = options ? Visibility.Visible : Visibility.Collapsed;
        Heading.Text = options ? T("Options") : T("Who did that?");
        GearButton.Content = options ? IsRtl ? "\uE72A" : "\uE72B" : "\uE713";
        GearButton.ToolTip = options ? T("Back") : T("Options");
        System.Windows.Automation.AutomationProperties.SetName(GearButton, options ? T("Back") : T("Options"));
        if (page == Page.List) Rows.SelectedIndex = -1;
        if (options)
        {
            FillBlocked();
            FillKnown();
            Quiet.Visibility = Visibility.Collapsed;
            // Start afresh each time, so a program installed since then is found.
            _installed = null;
            _find!.Text = "";
            _offers.Children.Clear();
        }
        Fill();
        // Read out by a screen reader as soon as the card opens.
        System.Windows.Automation.AutomationProperties.SetName(this, page == Page.Answer ? $"{Says.Text} {SaysWhat.Text}" : Heading.Text);
    }

    void Fill()
    {
        if (OptionsPage.Visibility == Visibility.Visible) return;
        var o = App.Options;
        var from = DateTime.Now.AddMinutes(-o.Minutes);
        // Notifications also explain the sounds of Windows, so they are read for either option.
        bool ask = _watcher != null && (o.Notifications || o.WindowsSounds);
        string? error = null;
        List<Note> notes = ask ? NotificationLog.Since(from, out error, o.WebsiteNames) : [];
        // Windows may be writing the list just now. What was read a moment ago is still true.
        _unread = error != null;
        if (_unread) notes = _notes.Where(n => n.Time >= from).ToList(); else _notes = notes;
        var answers = _watcher == null ? Examples.List : Answers.Make(_watcher.Since(from), notes, o, _watcher.Processes, NameOf);

        string? open = (Rows.SelectedItem as Row)?.Answer.Title;
        // Nothing moves under the mouse, or a click meant for one program would block another.
        bool hold = Rows.IsMouseOver && _rows.Count > 0;
        if (hold) foreach (var r in _rows) if (answers.Find(a => a.Title == r.Answer.Title) is { } a) r.Take(a);
        for (int i = 0; i < answers.Count && !hold; i++)
        {
            int at = i;
            while (at < _rows.Count && _rows[at].Answer.Title != answers[i].Title) at++;
            if (at == _rows.Count) _rows.Insert(i, new(answers[i], IsBlocked));
            else { if (at != i) _rows.Move(at, i); _rows[i].Take(answers[i]); }
        }
        while (_rows.Count > answers.Count && !hold) _rows.RemoveAt(_rows.Count - 1);
        Quiet.Text = T("All quiet.") + "\n" + T("Nothing has happened lately.");
        Quiet.Visibility = Rows.Visibility == Visibility.Visible && _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (open != null && Rows.SelectedItem == null) Rows.SelectedItem = _rows.FirstOrDefault(r => r.Answer.Title == open);

        // The answer stays the same while it is being read; newer things go into the list.
        bool first = _said == null;
        _said ??= _wanted ?? answers.FirstOrDefault();
        Detective.Sleep(_said == null);
        AllowButton.Visibility = _watcher != null && o.WindowsSounds && o.ExactNames && !_watcher.Exact.On ? Visibility.Visible : Visibility.Collapsed;
        EarlierButton.Visibility = answers.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        OptionsButton.Visibility = answers.Count > 1 ? Visibility.Collapsed : Visibility.Visible;
        if (_said == null)
        {
            bool any = _watcher == null || o.Sounds || o.WindowsSounds || o.VanishedWindows || o.FocusTaken || o.Popups || o.Notifications;
            (Says.Text, SaysWhat.Text, SaysWhen.Text) = (T("All quiet."), !any ? T("Nothing is being watched. Switch something on in the options.")
                : _unread ? T("The notifications of Windows could not be read, so one may be missing.") : T("Nothing has happened lately."), T("Press {0} when something does.", Shortcut));
            SaysWhen.Visibility = o.Shortcut ? Visibility.Visible : Visibility.Collapsed;
            StopButton.Visibility = BlockButton.Visibility = KnowButton.Visibility = SaysStop.Visibility = Visibility.Collapsed;
            return;
        }
        SaysWhen.Visibility = Visibility.Visible;
        SaysWhen.Text = Long(DateTime.Now - _said.Time);
        if (!first) return;
        (Says.Text, SaysWhat.Text) = _said.Spoken;
        _explained = false;
        // Without a way to stop it, the reason is what helps: it names the programs that may have done it.
        SaysStop.Text = _said.Reason;
        BlockButton.Visibility = _said.Block != null ? Visibility.Visible : Visibility.Collapsed;
        BlockButton.Content = IsBlocked(_said.Block) ? T("Undo") : T("Block");
        KnowButton.Visibility = CanKnow(_said) ? Visibility.Visible : Visibility.Collapsed;
        KnowButton.Content = KnowText(_said);
        SaysStop.Visibility = _said.HowToStop.Length == 0 && _said.Reason.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        StopButton.Content = T("Stop it");
        StopButton.Visibility = _said.HowToStop.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static Brush Paint(string color) { var b = (Brush)new BrushConverter().ConvertFromString(color)!; b.Freeze(); return b; }

    string NameOf(string app) => _names.TryGetValue(app, out var n) ? n : _names[app] = NotificationLog.NameOf(app);

    static string Short(TimeSpan d) => d.TotalSeconds < 5 ? T("now") : d.TotalSeconds < 60 ? T("{0} s", (int)d.TotalSeconds) : T("{0} min", Math.Round(d.TotalMinutes));

    static string Long(TimeSpan d) => d.TotalSeconds < 5 ? T("Just now") : d.TotalSeconds < 60 ? T("{0} seconds ago", (int)d.TotalSeconds)
        : d.TotalSeconds < 90 ? T("1 minute ago") : T("{0} minutes ago", Math.Round(d.TotalMinutes));

    static ImageSource? IconOf(string? program)
    {
        if (program == null) return null;
        if (Icons.TryGetValue(program, out var known)) return known;
        ImageSource? image = null;
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(program);
            if (icon != null) image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image?.Freeze();
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }
        return Icons[program] = image;
    }

    void OnPage(object s, RoutedEventArgs e) { if (((FrameworkElement)s).DataContext is Row { Answer.SettingsPage: { } p }) Launch(p, ""); }
    void OnFolder(object s, RoutedEventArgs e) { if (((FrameworkElement)s).DataContext is Row { Answer.Program: { } p }) Launch("explorer.exe", $"/select,\"{p}\""); }

    void Tell(string text)
    {
        _asking = true;
        MessageBox.Show(this, text, Title);
        _asking = false;
    }

    void Launch(string what, string arguments)
    {
        try { Process.Start(new ProcessStartInfo(what, arguments) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException) { Tell(T("Windows could not open it: {0}", e.Message)); }
    }

    readonly StackPanel _blocked = new();

    /// <summary>Everything the user blocked, each with a switch that takes it back.</summary>
    void FillBlocked()
    {
        _blocked.Children.Clear();
        var all = _watcher?.Blocks.All ?? Examples.Blocked;
        if (all.Count == 0) return;
        Head(T("Blocked"), _blocked);
        foreach (var b in all)
        {
            TextBlock? note = null;
            var c = Switch(b.Name, Now(), b.On, v => { _watcher?.Blocks.Set(b, v); note!.Text = Now(); }, _blocked);
            note = (TextBlock)((StackPanel)c.Content).Children[1];
            c.SetBinding(System.Windows.Automation.AutomationProperties.HelpTextProperty, new System.Windows.Data.Binding("Text") { Source = note });
            string Now() => b.On ? b.Meaning : T("It is allowed again.");
        }
        _blocked.Margin = new(0, 0, 0, 16);
    }

    void BuildOptions()
    {
        var o = App.Options;
        Switches.Children.Add(_blocked);
        Head(T("Comes up by itself"));
        Switch(T("When it was an unknown program"), T("The card comes up for a few seconds and leaves your work in front. Programs ticked below never bring it up."), o.ShowUnknown, v => o.ShowUnknown = v);
        Switches.Children.Add(_known);
        BuildFind();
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
        Label(T("Theme"));
        Choose("theme", [("", T("Like Windows")), ("Light", T("Light")), ("Dark", T("Dark"))], o.Theme, v => { o.Theme = v; ((App)Application.Current).UseColors(); });
        CheckBox? key = null;
        key = Switch(T("Open with {0}", Shortcut), "", o.Shortcut, v =>
        {
            o.Shortcut = v;
            if (((App)Application.Current).UseShortcut()) return;
            o.Shortcut = false;
            key!.IsChecked = false;
            Tell(T("Another program already uses {0}.", Shortcut));
        });
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
            Switch(T("Start with Windows"), "", k?.GetValue(RunName) != null, v =>
            {
                using var w = Registry.CurrentUser.CreateSubKey(RunKey);
                if (v) w.SetValue(RunName, $"\"{Environment.ProcessPath}\" --quiet"); else w.DeleteValue(RunName, false);
            });
        Switch(T("Look for updates"), T("Asks GitHub for the number of the newest version, after each start and once a day. Nothing else uses the internet."), o.Updates, v => o.Updates = v);
        var about = new DockPanel { Margin = new(0, 5, 0, 6) };
        _look = new Button { Style = (Style)Resources["Pill"], VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
        _look.Click += OnUpdate;
        DockPanel.SetDock(_look, Dock.Right);
        about.Children.Add(_look);
        _version = new TextBlock { Text = T("Version {0}", App.Version), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _version.SetResourceReference(ForegroundProperty, "Text");
        about.Children.Add(_version);
        Switches.Children.Add(about);
        ShowUpdate();
        var pick = new ComboBox { ItemsSource = Languages.Select(l => l.Name).ToList(), SelectedIndex = Array.FindIndex(Languages, l => l.Code == Words.Language), MinWidth = 120 };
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
        Head(T("Remember the last"));
        Choose("minutes", new[] { 5, 10, 30, 60 }.Select(m => (m, T("{0} min", m))), o.Minutes, v => o.Minutes = v);
    }

    void Choose<V>(string group, IEnumerable<(V Value, string Text)> all, V now, Action<V> set)
    {
        var row = new WrapPanel();
        foreach (var (value, text) in all)
        {
            var c = new RadioButton { Content = text, IsChecked = Equals(value, now), GroupName = group, Style = (Style)Resources["Choice"] };
            c.Checked += (_, _) => { set(value); Save(); };
            row.Children.Add(c);
        }
        Switches.Children.Add(row);
    }

    void Label(string text, Panel? into = null)
    {
        var t = new TextBlock { Text = text, Margin = new(0, 5, 0, 5) };
        t.SetResourceReference(ForegroundProperty, "Text");
        (into ?? Switches).Children.Add(t);
    }

    void Head(string text, Panel? into = null)
    {
        var t = new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new(0, (into ?? Switches).Children.Count < (into == null ? 2 : 1) ? 0 : 16, 0, 4) };
        t.SetResourceReference(ForegroundProperty, "Accent");
        (into ?? Switches).Children.Add(t);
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
        var c = new CheckBox { Content = words, IsChecked = on, Style = (Style)Resources["Toggle"] };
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
