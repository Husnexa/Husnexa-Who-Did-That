using Microsoft.Win32;
using static WhoDidThat.Core.Words;

namespace WhoDidThat.Core;

public sealed record Answer(DateTime Time, string Who, string Did, string Reason, string HowToStop, string? Program, string? SettingsPage, int Times = 1)
{
    public Kind Kind { get; init; }

    /// <summary>What the app itself can stop, if the user wants that.</summary>
    public Block? Block { get; init; }

    /// <summary>Known, worked out, or not known at all.</summary>
    public Certainty Certainty { get; init; }

    /// <summary>What it did, without a "probably" in it.</summary>
    public string Act { get; init; } = Did;
    /// <summary>Who really asked for it, when the program itself only carries out commands, such as PowerShell.</summary>
    public string? Behind { get; init; }
    /// <summary>And its file.</summary>
    public string? BehindProgram { get; init; }
    /// <summary>It came right after a click of the user, or while the user was working with the program.</summary>
    public bool AfterClick { get; init; }
    public string Title => $"{Who} {Did}";
    public string DidOften => Times > 1 ? T("{0} ({1} times)", Did, Times) : Did;

    /// <summary>What the detective says: first who, then what. It admits when it does not know.</summary>
    public (string Who, string What) Spoken => Certainty switch
    {
        Certainty.None when Kind == Kind.SystemSound => (T("I am not sure yet."), T("Windows played a sound for some program.")),
        Certainty.None => (T("I could not see who it was."), Sentence(Act)),
        Certainty.Maybe => (T("Maybe it was {0}.", Who), Sentence(Act)),
        Certainty.Probable => (Behind == null ? T("It was probably {0}.", Who) : T("It was probably {0}, started by {1}.", Who, Behind), Sentence(Act)),
        _ => (Behind == null ? T("It was {0}.", Who) : T("It was {0}, started by {1}.", Who, Behind), Sentence(Act)),
    };
}

public enum Certainty { Sure, Probable, Maybe, None }

/// <summary>Turns what was noticed into plain sentences, and says how to stop it. It stops nothing itself; <see cref="Blocks"/> does, when the user asks.</summary>
public static class Answers
{
    public static List<Answer> Make(IReadOnlyList<Happening> seen, IReadOnlyList<Note> notes, Options o, ProcessTable processes,
        Func<string, string> appName)
    {
        var all = new List<Answer>();
        // One window can open, take the focus and vanish. Only the most telling of these is shown.
        var told = new HashSet<nint>();
        foreach (var kind in new[] { Kind.WindowVanished, Kind.FocusTaken, Kind.WindowOpened })
        {
            bool on = kind switch { Kind.WindowVanished => o.VanishedWindows, Kind.FocusTaken => o.FocusTaken, _ => o.Popups };
            foreach (var h in seen.Where(h => on && (h.Kind == kind || kind == Kind.FocusTaken && h.Kind == Kind.FocusByUser && h.AfterChoice) && (kind == Kind.FocusTaken || h.Uninvited || h.AfterChoice || kind == Kind.WindowOpened && h.InUse || kind == Kind.WindowVanished && IsBlackWindow(h))))
                if (told.Add(h.Window)) all.Add(OfWindow(h, processes, seen.Any(x => x.Kind == Kind.WindowOpened && (x.Uninvited || x.AfterChoice) && x.Window == h.Window && (x.Time - h.Time).Duration() < TimeSpan.FromSeconds(2))) with { Kind = kind });
        }
        foreach (var h in seen)
        {
            if (h.Kind == Kind.Sound && o.Sounds && h.Who is { } w)
                all.Add(new(h.Time, w.Name, T("made a sound"), Origin(w, processes), T("Turn it down in the volume mixer, or look in the settings of {0}.", w.Name), w.Path, "ms-settings:apps-volume") { Kind = Kind.Sound, Behind = Behind(w, processes), BehindProgram = Starter(w, processes)?.Path, Block = w.Path == null ? null : new() { Kind = BlockKind.Sound, Name = w.Name, Target = w.Path } });
            if (h.Kind != Kind.SystemSound || !o.WindowsSounds) continue;
            var ting = OfSystemSound(h, notes, seen, processes, appName);
            if (!o.ExactNames && ting.Certainty is Certainty.Maybe or Certainty.None) ting = ting with { Reason = $"{ting.Reason} {NameAtOnce}" };
            all.Add(ting with { Kind = Kind.SystemSound, Block = new() { Kind = BlockKind.WindowsSounds, Name = "Windows" } });
        }
        if (o.Notifications)
            foreach (var n in notes)
            {
                string app = appName(n.App);
                all.Add(new(n.Time, n.Site ?? app, n.Site == null ? T("sent a notification") : T("sent a notification through {0}", app), "",
                    n.Site == null ? T("Switch off {0} on the notifications page of Windows.", app)
                        : T("In {0}, open Settings, search for Notifications, and block {1}.", app, n.Site), null,
                        // The page of Windows only knows the browser as a whole.
                        n.Site == null ? "ms-settings:notifications" : null) { Kind = Kind.Notification });
            }
        return Fold(all.OrderByDescending(a => a.Time));
    }

    public static string NameAtOnce => T("With \"{0}\" in the options it has a name at the first sound.", T("Exact names for sounds of Windows"));

    /// <summary>A black window that flashes is never what the user asked for, even right after a click.</summary>
    static bool IsBlackWindow(Happening h) => h.Detail.Contains("[CASCADIA_HOSTING_WINDOW_CLASS]") || h.Detail.Contains("[ConsoleWindowClass]");

    static Answer OfWindow(Happening h, ProcessTable processes, bool isNew)
    {
        string name = h.Who?.Name ?? T("An unknown program");
        string did = h.Kind switch
        {
            Kind.WindowVanished => h.Seconds < 0.95 ? T("opened a window and closed it after less than a second")
                : h.Seconds < 1.5 ? T("opened a window and closed it after about a second") : T("opened a window and closed it after {0} seconds", Math.Round(h.Seconds)),
            Kind.FocusByUser when isNew => T("opened a window right after your click"),
            Kind.WindowOpened when h.AfterChoice => T("opened a window right after your click"),
            Kind.WindowOpened when h.InUse => T("opened a window while you were using it"),
            Kind.FocusByUser => T("came to the front right after your click"),
            Kind.FocusTaken when isNew => T("opened a window by itself, in front of the others"),
            Kind.FocusTaken => T("jumped to the front"),
            _ => T("opened a window by itself"),
        };
        string reason = h.Title.Length > 0 && !h.Title.Equals(h.Who?.Path, StringComparison.OrdinalIgnoreCase) ? T("The window was called \"{0}\".", h.Title) + " " : "";
        if (h.Who == null) return new(h.Time, name, did, (reason + T("It was gone before Windows could name it.")).Trim(), "", null, null) { Certainty = Certainty.None };
        if (!h.Sure) reason = T("Probably this program.") + " " + reason;
        var (stop, page) = HowToStop(h.Who, processes);
        return new(h.Time, name, did, (reason + Origin(h.Who, processes)).Trim(), stop, h.Who.Path, page) { Certainty = h.Sure ? Certainty.Sure : Certainty.Probable, Behind = Behind(h.Who, processes), BehindProgram = Starter(h.Who, processes)?.Path, AfterClick = h.AfterChoice || h.InUse && !h.Corner || h.Kind == Kind.FocusByUser,
            Block = h.Kind is (Kind.FocusTaken or Kind.FocusByUser) && !isNew ? null : Blocks.ForWindow(h, Behind(h.Who, processes)) };
    }

    static Answer OfSystemSound(Happening h, IReadOnlyList<Note> notes, IReadOnlyList<Happening> seen, ProcessTable processes, Func<string, string> appName)
    {
        const string page = "ms-settings:sound";
        var (name, why) = SystemSoundSource.Find(h.Time, notes, seen);
        // What came beside the sound is only a guess; who asked Windows for it is not. Windows itself asks for notifications.
        if (name != null && (h.Who == null || why == "notification" && IsWindows(h.Who)))
            return why == "notification"
                ? new(h.Time, appName(name), T("made Windows play a sound"), T("A notification came at the same moment."), T("Switch off its sound on the notifications page of Windows."), null, "ms-settings:notifications")
                : Probably(name, T("Its window opened at the same moment."), null);
        if (h.Who is { } asker)
            return new(h.Time, asker.Name, h.Sure ? T("made Windows play a sound") : T("probably made Windows play a sound"), Origin(asker, processes), T("Look in the settings of {0}.", asker.Name), asker.Path, page) { Behind = Behind(asker, processes), Certainty = h.Sure ? Certainty.Sure : Certainty.Probable, Act = T("made Windows play a sound") };
        var likely = h.Suspects.Where(s => s.Share >= 0.1).Select(s => (Facts: processes.Find(s.Pid), s.Share, s.Streak, s.CanBeNamed)).Where(s => s.Facts != null)
            .GroupBy(s => s.Facts!.Name).Select(g => (Name: g.Key, g.First().Facts!.Path, Share: g.Sum(x => x.Share), Streak: g.Max(x => x.Streak), CanBeNamed: g.Any(x => x.CanBeNamed))).OrderByDescending(s => s.Share).ToList();
        if (likely.Count > 0 && likely[0].CanBeNamed)
            return Probably(likely[0].Name, likely[0].Streak > 1 ? T("This program was awake at that very moment, {0} times in a row.", likely[0].Streak) : T("This program was awake at that very moment."), likely[0].Path);
        if (likely.Count > 0 && likely[0].Share >= 0.85)
            return new(h.Time, likely[0].Name, T("may have made Windows play a sound"), Awake(1), T("Look in the settings of {0}.", likely[0].Name), likely[0].Path, page)
                { Certainty = Certainty.Maybe, Act = T("made Windows play a sound") };
        return new(h.Time, "Windows", T("played a sound for some program"), likely.Count == 0 ? T("No program could be matched to it.") : Awake(3), "", null, page) { Certainty = Certainty.None };

        string Awake(int most) => T("Awake at that moment: {0}. If the sound comes again, the answer gets better.", string.Join(", ", likely.Take(most).Select(l => l.Name)));

        Answer Probably(string who, string because, string? path) => new(h.Time, who, T("probably made Windows play a sound"), because, T("Look in the settings of {0}.", who), path, page)
            { Certainty = Certainty.Probable, Act = T("made Windows play a sound") };
    }

    static bool IsWindows(ProcessFacts p) => p.Path == null || p.Path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\", StringComparison.OrdinalIgnoreCase);

    static string Origin(ProcessFacts p, ProcessTable processes)
    {
        var parent = processes.ParentOf(p);
        if (parent == null) return "";
        if (IsScheduler(parent)) return T("It was started by a scheduled task of Windows.");
        if (parent.Exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) || parent.Exe.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase)) return "";
        return parent.Path == p.Path ? "" : T("It was started by {0}.", parent.Name);
    }

    static readonly HashSet<string> Helpers = new(StringComparer.OrdinalIgnoreCase)
        { "powershell.exe", "pwsh.exe", "cmd.exe", "conhost.exe", "openconsole.exe", "wscript.exe", "cscript.exe", "rundll32.exe", "mshta.exe", "bash.exe", "sh.exe" };

    /// <summary>Goes up from a helper to the first program that is not one. Nothing when the user or Windows started it.</summary>
    public static string? Behind(ProcessFacts p, ProcessTable processes) => Starter(p, processes)?.Name;

    static ProcessFacts? Starter(ProcessFacts p, ProcessTable processes)
    {
        ProcessFacts? x = p;
        for (int i = 0; x != null && i < 20 && Helpers.Contains(x.Exe); i++) x = processes.ParentOf(x);
        return x == null || x == p || Helpers.Contains(x.Exe) || x.Exe.ToLowerInvariant() is "explorer.exe" or "svchost.exe" or "services.exe" or "windowsterminal.exe" or "system" ? null : x;
    }

    static bool IsScheduler(ProcessFacts p) => p.Exe.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase)
        && p.Command?.Contains("Schedule", StringComparison.OrdinalIgnoreCase) == true;

    static (string Text, string Page) HowToStop(ProcessFacts p, ProcessTable processes)
    {
        for (ProcessFacts? x = p, last = null; x != null && x != last; last = x, x = processes.ParentOf(x))
        {
            if (IsScheduler(x)) return (T("Open Task Scheduler, look for the task that starts this program, and disable it."), "taskschd.msc");
            if (x.Path != null && StartsWithWindows(x.Path)) return (T("{0} starts together with Windows. Switch it off on the startup page.", x.Name), "ms-settings:startupapps");
        }
        return (T("If you do not need {0}, you can remove it on the apps page of Windows. Otherwise look in its settings.", p.Name), "ms-settings:appsfeatures");
    }

    static bool StartsWithWindows(string path)
    {
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            foreach (string key in new[] { run, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" })
            {
                using var k = root.OpenSubKey(key);
                if (k != null && k.GetValueNames().Any(n => k.GetValue(n) is string v && v.Contains(path, StringComparison.OrdinalIgnoreCase))) return true;
            }
        return false;
    }

    /// <summary>Says on the button where it leads.</summary>
    public static string PageName(string? page) => page switch
    {
        "ms-settings:startupapps" => T("Open startup apps"), "ms-settings:notifications" => T("Open notifications"), "ms-settings:apps-volume" => T("Open volume mixer"),
        "ms-settings:appsfeatures" => T("Open installed apps"), "ms-settings:sound" => T("Open sound settings"), "taskschd.msc" => T("Open Task Scheduler"), _ => T("Open settings"),
    };

    /// <summary>The same thing again and again becomes one line with a count.</summary>
    static List<Answer> Fold(IEnumerable<Answer> all)
    {
        var result = new List<Answer>();
        foreach (var a in all)
        {
            int same = result.FindIndex(r => r.Title == a.Title);
            if (same >= 0) result[same] = result[same] with { Times = result[same].Times + 1 };
            else result.Add(a);
        }
        return result;
    }
}
