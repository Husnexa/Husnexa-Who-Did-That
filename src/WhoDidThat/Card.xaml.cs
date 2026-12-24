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
using System.Windows.Threading;
using WhoDidThat.Core;
using static WhoDidThat.Core.Words;

namespace WhoDidThat;

/// <summary>The little card beside the clock: one answer. A click on it opens the app.</summary>
public partial class Card : Window
{
    readonly Watcher? _watcher;
    readonly Lately _lately;
    readonly Alerts _alerts = new(App.Options);
    readonly TranslateTransform _hop = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) }, _leave = new();
    Answer? _said;
    Version? _news, _waiting;
    bool _asking, _dropped, _explained;
    long _shown;

    /// <param name="watcher">Null shows invented examples, for pictures.</param>
    public Card(Watcher? watcher)
    {
        _watcher = watcher;
        _lately = new(watcher);
        InitializeComponent();
        // Chinese, Japanese and Korean share characters that look different in each of them.
        if (Words.Language is "zh" or "ja" or "ko") Language = System.Windows.Markup.XmlLanguage.GetLanguage(Words.Language == "zh" ? "zh-CN" : Words.Language);
        if (IsRtl) Talk.FlowDirection = FlowDirection.RightToLeft;
        Detective.RenderTransform = _hop;
        _timer.Tick += (_, _) => Fill();
        IsVisibleChanged += (_, _) => _timer.IsEnabled = IsVisible;
        Deactivated += (_, _) => LostFront();
        _leave.Tick += (_, _) => { if (IsMouseOver || IsActive || _asking) return; _leave.Stop(); Away(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Away(); e.Handled = true; } };
    }

    /// <summary>For the keys: a look that ends with a click elsewhere or the keys again.</summary>
    public void Glance(Action colors)
    {
        if (IsVisible && IsActive) { Away(); return; }
        bool open = IsVisible;
        colors();
        // The keys ask who did that. When something just happened it is said first, and the news comes back afterwards.
        if (open && _news != null && !Updating && _lately.Read(TimeSpan.FromMinutes(2)).Count > 0) (_waiting, open) = (_news, false);
        _leave.Stop();
        _shown = Environment.TickCount64;
        if (!open) Say(null, null);
        Place();
        if (!open) { Hopping(); Show(); }
        Activate();
        SetForegroundWindow(new WindowInteropHelper(this).Handle);
    }

    /// <summary>Comes up by itself for a few seconds when it was a program the user does not know. The work in front stays in front.</summary>
    public void ShowUnknown(Action colors)
    {
        if (IsVisible && _news == null || _watcher == null || Updating) return;
        var now = _lately.Read(TimeSpan.FromSeconds(20)).Where(a => a.Kind != Kind.Sound || !_lately.IsBlocked(a.Block)).ToList();
        if (Alerts.Learn(App.Options, now)) App.Options.Save();
        if (_alerts.Next(now, DateTime.Now, ProgramInFront()) is not { } a) return;
        // The news comes back once this is over.
        _waiting = _news;
        ComeUp(colors, a, null);
        LeaveSoon();
    }

    /// <summary>Tells about a new version. This card stays until it is answered, still without taking the front.</summary>
    /// <returns>False while the user is looking at something else in the card.</returns>
    public bool ShowNews(Version newer, Action colors)
    {
        if (IsVisible) return false;
        _leave.Stop();
        ComeUp(colors, null, newer);
        return true;
    }

    /// <summary>With the mouse on the card it waits once more.</summary>
    void LeaveSoon() { _leave.Interval = TimeSpan.FromSeconds(Math.Clamp(App.Options.CardSeconds, 2, 120)); _leave.Start(); }

    void ComeUp(Action colors, Answer? answer, Version? news)
    {
        colors();
        Say(answer, news);
        ShowActivated = false;
        Place();
        Hopping();
        Show();
        ShowActivated = true;
        Common.ReadOut(Says, $"{Says.Text} {SaysWhat.Text}");
    }

    void Hopping()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        _hop.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(115, 0, TimeSpan.FromMilliseconds(340)) { EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } });
        Bubble.BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames
        {
            KeyFrames = { new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)), new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(130))), new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(280))) },
        });
    }

    string? ProgramInFront()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
        return _watcher!.Processes.Find(pid)?.Path;
    }

    /// <summary>In the corner beside the clock, on the screen with the mouse.</summary>
    void Place()
    {
        var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        nint h = new WindowInteropHelper(this).EnsureHandle();
        // Moved there first, because each screen can have a scale of its own.
        SetWindowPos(h, 0, area.Left + area.Width / 2, area.Top + area.Height / 2, 0, 0, 0x15);
        double scale = GetDpiForWindow(h) / 96.0;
        Enlarge(Common.TextSize, new Rect(0, 0, area.Width / scale, area.Height / scale));
        int wide = (int)Math.Round(Width * scale), high = (int)Math.Round(Height * scale);
        SetWindowPos(h, 0, area.Right - wide, area.Bottom - high, wide, high, 0x14);
    }

    /// <summary>The whole card grows with the text, as far as the screen has room for it.</summary>
    public void Enlarge(double size, Rect area)
    {
        size = Math.Max(1, Math.Min(size, Math.Min(area.Height / 500, area.Width / 400)));
        Root.LayoutTransform = new ScaleTransform(size, size);
        Width = 400 * size;
        Height = Math.Min(750 * size, area.Height);
    }

    /// <summary>What was in front closes just after the card came. That is no click elsewhere.</summary>
    void LostFront()
    {
        if (_asking || !IsVisible || Updating || _news != null) return;
        if (Environment.TickCount64 - _shown >= 1000) Away(); else LeaveSoon();
    }

    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern int GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32")] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32")] static extern uint GetDpiForWindow(nint h);
    [DllImport("user32")] static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int high, uint flags);

    static bool Updating => ((App)Application.Current).Updating;

    public void Away()
    {
        _leave.Stop();
        if (IsVisible) Hide();
        if (_waiting is not { } news) return;
        _waiting = null;
        ComeUp(() => { }, null, news);
    }

        protected override void OnClosing(CancelEventArgs e) { if (_dropped) return; e.Cancel = true; Away(); }
    public void Discard() { _dropped = _asking = true; Close(); }

    void OnLater(object s, RoutedEventArgs e) => Away();
    void OnCard(object s, MouseButtonEventArgs e) => OpenApp();
    void OnApp(object s, RoutedEventArgs e) => OpenApp();

    /// <summary>The app opens where the card left off: at this answer, or at the new version.</summary>
    void OpenApp()
    {
        if (Updating) return;
        var (said, news) = (_said, _news);
        _waiting = null;
        Away();
        ((App)Application.Current).Open(news != null ? MainWindow.Page.Options : MainWindow.Page.List, said);
    }

    /// <summary>The first press explains what to do, the second opens the page of Windows.</summary>
    void OnStop(object s, RoutedEventArgs e)
    {
        if (_said is not { } a) return;
        if (!_explained) Explain();
        else if (a.SettingsPage != null && Common.Launch(a.SettingsPage) is { } wrong) Tell(wrong);
    }

    async void OnUpdate(object s, RoutedEventArgs e)
    {
        if (Updating) return;
        UpdateButton.IsEnabled = LaterButton.IsEnabled = AppButton.IsEnabled = false;
        Note(T("Getting the new version. The app then starts again by itself."));
        if (await ((App)Application.Current).Update(new Progress<int>(p => SaysStop.Text = Common.Getting(p))) is { } wrong)
        {
            Note("");
            Tell(T("The update did not work, so this version stays. {0}", wrong));
        }
        UpdateButton.IsEnabled = LaterButton.IsEnabled = AppButton.IsEnabled = true;
    }

    /// <summary>Windows asks the user, which takes as long as it takes. The card stays open meanwhile.</summary>
    async void OnAllow(object s, RoutedEventArgs e)
    {
        AllowButton.IsEnabled = false;
        _asking = true;
        string? wrong = await ((App)Application.Current).AskExact();
        _asking = false;
        AllowButton.IsEnabled = true;
        if (wrong != null) Tell(wrong);
        Fill();
    }

    void OnBlock(object s, RoutedEventArgs e)
    {
        if (_said?.Block is not { } b) return;
        bool on = !_lately.IsBlocked(b);
        _watcher?.Blocks.Set(b, on);
        Note(on ? b.Meaning : T("It is allowed again."));
        _explained = false;
        StopButton.Content = T("How to stop it");
        StopButton.Visibility = Seen(!on && _said.HowToStop.Length > 0);
        BlockButton.Content = Common.BlockText(b, on);
    }

    void OnKnow(object s, RoutedEventArgs e)
    {
        if (_said is not { } a) return;
        string who = Common.Doer(a);
        bool known = !Alerts.Knows(App.Options, a);
        Alerts.Set(App.Options, a, known);
        ((App)Application.Current).OptionsChanged();
        KnowButton.Content = Common.KnowText(a);
        Note(known ? T("{0} no longer brings up the card. The list still shows it.", who) : "");
    }

    public void Explain()
    {
        _explained = true;
        StopButton.Content = Answers.PageName(_said!.SettingsPage);
        StopButton.Visibility = Seen(_said.SettingsPage != null);
        Note(_said.HowToStop);
    }

    /// <summary>The lines under the answer, read out by a screen reader.</summary>
    void Note(string text)
    {
        SaysStop.Text = text;
        SaysStop.Visibility = Seen(text.Length > 0);
        if (text.Length > 0) Common.ReadOut(SaysStop, text);
    }

    static Visibility Seen(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A given answer, a new version, or without either the newest thing that happened.</summary>
    public void Say(Answer? answer, Version? news)
    {
        (_said, _news, _explained) = (answer, news, false);
        UpdateButton.Visibility = LaterButton.Visibility = Seen(news != null);
        StopButton.Visibility = BlockButton.Visibility = KnowButton.Visibility = AllowButton.Visibility = SaysStop.Visibility = SaysWhen.Visibility = Visibility.Collapsed;
        if (news != null)
        {
            Detective.Sleep(false);
            UpdateButton.Content = T("Update to {0}", news);
            (Says.Text, SaysWhat.Text) = (T("Version {0} is here.", news), T("You have {0}. One press puts the new one in place, and your options stay.", App.Version));
        }
        else { if (answer != null) Tell(answer); Fill(); }
        // Read out by a screen reader as soon as the card opens.
        System.Windows.Automation.AutomationProperties.SetName(this, $"{Says.Text} {SaysWhat.Text}");
    }

    /// <summary>The answer stays the same while it is being read; newer things go into the list of the app.</summary>
    void Fill()
    {
        if (_news != null) return;
        var o = App.Options;
        AllowButton.Visibility = Seen(_watcher != null && o.WindowsSounds && o.ExactNames && !_watcher.Exact.On);
        if (_said == null && _lately.Read(TimeSpan.FromMinutes(o.Minutes)).FirstOrDefault() is { } newest) Tell(newest);
        Detective.Sleep(_said == null);
        SaysWhen.Visibility = Seen(_said != null || o.Shortcut && !((App)Application.Current).ShortcutTaken);
        if (_said != null) { SaysWhen.Text = Common.Long(DateTime.Now - _said.Time); return; }
        (Says.Text, SaysWhat.Text, SaysWhen.Text) = (T("All quiet."), Common.WhyQuiet(_watcher != null, _lately), T("Press {0} when something does.", Common.Shortcut));
    }

    void Tell(Answer a)
    {
        _said = a;
        (Says.Text, SaysWhat.Text) = a.Spoken;
        BlockButton.Visibility = Seen(a.Block != null);
        BlockButton.Content = Common.BlockText(a.Block, _lately.IsBlocked(a.Block));
        KnowButton.Visibility = Seen(Common.CanKnow(a));
        KnowButton.Content = Common.KnowText(a);
        // Without a way to stop it, the reason is what helps: it names the programs that may have done it.
        SaysStop.Text = a.Reason;
        SaysStop.Visibility = Seen((a.HowToStop.Length == 0 || a.Certainty == Certainty.Maybe) && a.Reason.Length > 0);
        if (Alerts.Pretends(App.Options, a)) (SaysStop.Text, SaysStop.Visibility) = (T("It has the name of a program you know, but it is another file: {0}", a.Behind != null ? a.BehindProgram! : a.Program!), Visibility.Visible);
        StopButton.Content = T("How to stop it");
        StopButton.Visibility = Seen(a.HowToStop.Length > 0);
    }

    void Tell(string text)
    {
        _asking = true;
        MessageBox.Show(this, text, Title);
        _asking = false;
    }
}
