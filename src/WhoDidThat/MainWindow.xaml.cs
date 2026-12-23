using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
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
        public Brush Tint => Answer.Kind switch { Kind.Sound or Kind.SystemSound => Orange, Kind.Notification => Purple, Kind.WindowVanished => Slate, _ => Teal };
        public bool Blocked => isOn(Answer.Block);
        public string BlockName => Blocked ? T("Undo") : T("Block");
        public string Meaning => Blocked ? Answer.Block!.Meaning : "";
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
    static readonly Brush Teal = Paint("#0E7490"), Orange = Paint("#B8421F"), Slate = Paint("#3C4A5E"), Purple = Paint("#6B4FC0");
    static readonly Dictionary<string, ImageSource?> Icons = [];
    readonly Watcher? _watcher;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Dictionary<string, string> _names = [];
    readonly ObservableCollection<Row> _rows = [];
    readonly TranslateTransform Hop = new();
    bool _asking, _dropped, _explained;
    List<Note> _notes = [];
    bool _unread;
    Answer? _said;
    long _hidden;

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
        Deactivated += (_, _) => { if (!_asking) Away(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Away(); e.Handled = true; } };
        BuildOptions();
    }

    public enum Page { Answer, List, Options }

    /// <summary>The detective hops up beside the clock. Calling it again while it is there sends it away.</summary>
    public void ShowNow(bool options)
    {
        if (IsVisible || Environment.TickCount64 - _hidden < 250) { Away(); return; }
        _said = null;
        Turn(options ? Page.Options : Page.Answer);
        var area = SystemParameters.WorkArea;
        Enlarge(TextSize, area);
        Left = area.Right - Width;
        Top = area.Bottom - Height;
        if (SystemParameters.ClientAreaAnimation)
        {
            Hop.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(115, 0, TimeSpan.FromMilliseconds(340)) { EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } });
            Bubble.BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames
            {
                KeyFrames = { new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)), new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(130))), new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(280))) },
            });
        }
        Show();
        Activate();
    }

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

    void Away() { if (IsVisible) { Hide(); _hidden = Environment.TickCount64; } }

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
        if (options) FillBlocked();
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
        if (open != null && Rows.SelectedItem == null) Rows.SelectedItem = _rows.FirstOrDefault(r => r.Answer.Title == open);

        // The answer stays the same while it is being read; newer things go into the list.
        bool first = _said == null;
        _said ??= answers.FirstOrDefault();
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
            StopButton.Visibility = BlockButton.Visibility = SaysStop.Visibility = Visibility.Collapsed;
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
        var row = new WrapPanel();
        foreach (int m in new[] { 5, 10, 30, 60 })
        {
            var c = new RadioButton { Content = T("{0} min", m), IsChecked = o.Minutes == m, GroupName = "minutes", Style = (Style)Resources["Choice"] };
            c.Checked += (_, _) => { o.Minutes = m; Save(); };
            row.Children.Add(c);
        }
        Switches.Children.Add(row);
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
