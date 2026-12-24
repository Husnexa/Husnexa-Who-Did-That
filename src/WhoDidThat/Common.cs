using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using WhoDidThat.Core;
using static WhoDidThat.Core.Words;

namespace WhoDidThat;

/// <summary>One line of the list.</summary>
public sealed class Row(Answer answer, Func<Block?, bool> isOn) : INotifyPropertyChanged
{
    public Answer Answer { get; private set; } = answer;
    public string Who => Answer.Who;
    public string Did => Answer.DidOften;
    public string When => Common.Short(DateTime.Now - Answer.Time);
    /// <summary>What a screen reader says for the row. Without the time, or it would say the row again each second.</summary>
    public string Spoken => $"{Who}, {Did}";
    public ImageSource? Icon { get; } = Common.IconOf(answer.Program);
    public string Glyph => Answer.Kind switch { Kind.Sound or Kind.SystemSound => "\uE767", Kind.Notification => "\uEA8F", _ => "\uE737" };
    public Brush Tint => Answer.Kind switch { Kind.Sound or Kind.SystemSound => Common.Cyan, Kind.Notification => Common.Indigo, Kind.WindowVanished => Common.Steel, _ => Common.Blue };
    public bool Blocked => isOn(Answer.Block);
    public string BlockName => Common.BlockText(Answer.Block, Blocked);
    public string Meaning => Blocked ? Answer.Block!.Meaning : "";
    public string KnowName => Common.KnowText(Answer);
    public Visibility HasKnow => Show(Common.CanKnow(Answer));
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

/// <summary>What happened lately, from the watcher and from the notifications of Windows.</summary>
/// <param name="watcher">Null shows invented examples, for pictures.</param>
public sealed class Lately(Watcher? watcher)
{
    readonly Dictionary<string, string> _names = [];
    List<Note> _notes = [];

    /// <summary>The notifications could not be read just now, so one may be missing.</summary>
    public bool Unread { get; private set; }

    /// <summary>The same for the sounds.</summary>
    public bool Deaf => watcher?.Sounds is { Enabled: true, Error: not null };

    public List<Answer> Read(TimeSpan back)
    {
        if (watcher == null) return Examples.List;
        var o = App.Options;
        var from = DateTime.Now - back;
        string? error = null;
        // Notifications also explain the sounds of Windows, so they are read for either option.
        List<Note> notes = o.Notifications || o.WindowsSounds ? NotificationLog.Since(from, out error, o.WebsiteNames) : [];
        // Windows may be writing the list just now. What was read a moment ago is still true.
        Unread = error != null;
        if (Unread) notes = _notes.Where(n => n.Time >= from).ToList(); else _notes = notes;
        return Answers.Make(watcher.Since(from), notes, o, watcher.Processes, NameOf);
    }

    public bool IsBlocked(Block? b) => b != null && watcher?.Blocks.IsOn(b) == true;
    public string NameOf(string app) => _names.TryGetValue(app, out var n) ? n : _names[app] = NotificationLog.NameOf(app);
}

/// <summary>What the card and the app both need.</summary>
static class Common
{
    /// <summary>On some keyboards Ctrl + Alt + W is AltGr + W and types a letter, so there are two others.</summary>
    public static readonly (string Code, string Text, uint Modifiers, uint Key)[] Combinations = [("", "Ctrl + Alt + W", 0x4003, 0x57), ("win", "Win + F9", 0x4008, 0x78), ("f9", "Ctrl + Alt + F9", 0x4003, 0x78)];
    public static (string Code, string Text, uint Modifiers, uint Key) Combination => Combinations.FirstOrDefault(c => c.Code == App.Options.Keys, Combinations[0]);
    public static string Shortcut => Combination.Text;

    public static readonly Brush Blue = Paint("#0A63D6"), Cyan = Paint("#007AA8"), Steel = Paint("#56616F"), Indigo = Paint("#3F4FC2");
    static readonly Dictionary<string, ImageSource?> Icons = [];

    static Brush Paint(string color) { var b = (Brush)new BrushConverter().ConvertFromString(color)!; b.Freeze(); return b; }

    public static string Short(TimeSpan d) => d.TotalSeconds < 5 ? T("now") : d.TotalSeconds < 60 ? T("{0} s", (int)d.TotalSeconds) : T("{0} min", Math.Round(d.TotalMinutes));

    public static string Long(TimeSpan d) => d.TotalSeconds < 5 ? T("Just now") : d.TotalSeconds < 60 ? T("{0} seconds ago", (int)d.TotalSeconds)
        : d.TotalSeconds < 90 ? T("1 minute ago") : T("{0} minutes ago", Math.Round(d.TotalMinutes));

    /// <summary>Whom "I know it" is about. Behind a helper such as PowerShell it is the program that used it, or everything done through PowerShell would count as known.</summary>
    public static string Doer(Answer a) => a.Behind ?? a.Who;

    /// <summary>The sounds of Windows can only be switched off for all programs, so the button says that before it is pressed.</summary>
    public static string BlockText(Block? b, bool on) => on ? T("Undo") : b?.Kind == BlockKind.WindowsSounds ? T("Mute all Windows sounds") : T("Block");

    public static string Getting(int percent) => T("Getting the new version: {0} %. The app then starts again by itself.", percent);

    public static string KnowText(Answer a) => Alerts.Knows(App.Options, Doer(a)) ? "\u2713 " + T("Known") : T("I know it");
    public static bool CanKnow(Answer a) => App.Options.ShowUnknown && a.Certainty is Certainty.Sure or Certainty.Probable;

    /// <summary>The line under "All quiet."</summary>
    public static string WhyQuiet(bool watching, Lately lately)
    {
        var o = App.Options;
        bool any = !watching || o.Sounds || o.WindowsSounds || o.VanishedWindows || o.FocusTaken || o.Popups || o.Notifications;
        return !any ? T("Nothing is being watched. Switch something on in the options.")
            : lately.Deaf ? T("The sounds could not be read just now, so one may be missing.")
            : lately.Unread ? T("The notifications of Windows could not be read, so one may be missing.") : T("Nothing has happened lately.");
    }

    /// <summary>The text size chosen in the accessibility settings of Windows, 1 to 2.25.</summary>
    public static double TextSize => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Accessibility", "TextScaleFactor", 100) is int percent ? Math.Clamp(percent / 100.0, 1, 2.25) : 1;

    /// <summary>Lets a screen reader say something that happened without the focus moving there.</summary>
    public static void ReadOut(UIElement at, string text) => UIElementAutomationPeer.CreatePeerForElement(at)?.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, text, "WhoDidThat");

    /// <returns>Null when it opened, otherwise what went wrong.</returns>
    public static string? Launch(string what, string arguments = "")
    {
        try { Process.Start(new ProcessStartInfo(what, arguments) { UseShellExecute = true })?.Dispose(); return null; }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException) { return T("Windows could not open it: {0}", e.Message); }
    }

    public static ImageSource? IconOf(string? program)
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
}
