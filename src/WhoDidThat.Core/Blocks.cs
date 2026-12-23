using System.Text.RegularExpressions;
using static WhoDidThat.Core.Words;

namespace WhoDidThat.Core;

public enum BlockKind { Sound, WindowsSounds, HideWindow, CloseWindow }

/// <summary>
/// One thing the user chose to stop. Notifications are not among them on purpose: Windows takes such a switch from another
/// program only in one direction, and a block that cannot be taken back is worse than none. Its own page does both.
/// </summary>
/// <remarks> It stays in the list when it is switched off, so it can be switched on again.</remarks>
public sealed class Block
{
    public BlockKind Kind { get; set; }
    public string Name { get; set; } = "";
    /// <summary>The file of the program.</summary>
    public string Target { get; set; } = "";
    /// <summary>For windows: which one of the program's windows is meant. Its other windows are left alone.</summary>
    public string Window { get; set; } = "";
    public string Title { get; set; } = "";
    public string Behind { get; set; } = "";
    public string Command { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public bool On { get; set; } = true;
    /// <summary>Something in Windows was changed by this app and still has to be put back when the block is lifted.</summary>
    public bool Changed { get; set; }

    public bool Same(Block b) => (Kind, Target.ToUpperInvariant(), Window, Title, Behind, Command) == (b.Kind, b.Target.ToUpperInvariant(), b.Window, b.Title, b.Behind, b.Command);

    /// <summary>What happens from now on, in one sentence.</summary>
    public string Meaning => Kind switch
    {
        BlockKind.Sound => T("All sounds of {0} are off.", Name),
        BlockKind.WindowsSounds => T("The sounds of Windows are off, for all programs."),
        BlockKind.HideWindow => T("This window of {0} is hidden as soon as it opens. The program goes on working.", Name),
        _ => T("This window of {0} is closed as soon as it opens.", Name),
    };
}

/// <summary>Does only what the user asked for, and can take every bit of it back.</summary>
public sealed partial class Blocks(Options options, Action save)
{
    readonly object _lock = new();
    readonly List<(nint Window, DateTime Time)> _handled = [];
    readonly HashSet<(nint Window, Block By)> _hidden = [];

    /// <summary>The sounds have to be looked at again.</summary>
    public event Action? SoundsChanged;

    public List<Block> All { get { lock (_lock) return [.. options.Blocked]; } }

    public bool IsOn(Block b) { lock (_lock) return Known(b)?.On == true; }

    Block? Known(Block b) => options.Blocked.Find(b.Same);

    public void Set(Block wanted, bool on)
    {
        Block b;
        lock (_lock)
        {
            if (Known(wanted) is { } known) b = known;
            else if (on) options.Blocked.Add(b = wanted);
            else return;
            b.On = on;
            if (!on) ShowAgain(b);
        }
        save();
        SoundsChanged?.Invoke();
    }

    /// <summary>When the app ends, no window stays hidden. The sounds are put back by <see cref="SoundWatch"/>.</summary>
    public void Rest() { lock (_lock) foreach (var b in options.Blocked) ShowAgain(b); }

    // ---- sounds

    internal bool AnySound { get { lock (_lock) return options.Blocked.Exists(b => b.Kind is (BlockKind.Sound or BlockKind.WindowsSounds) && (b.On || b.Changed)); } }

    /// <param name="path">Null for the sounds of Windows.</param>
    internal Block? ForSound(string? path, bool windows)
    {
        lock (_lock) return options.Blocked.Find(b => windows ? b.Kind == BlockKind.WindowsSounds : b.Kind == BlockKind.Sound && b.Target.Equals(path, StringComparison.OrdinalIgnoreCase));
    }

    internal void Mark(Block b, bool changed) { if (b.Changed == changed) return; b.Changed = changed; save(); }

    // ---- windows

    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
        { "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "arc.exe", "iexplore.exe" };

    public static bool IsConsole(string cls) => cls is "CASCADIA_HOSTING_WINDOW_CLASS" or "ConsoleWindowClass";

    /// <summary>What can be blocked about a window. Nothing for windows of Windows itself and of browsers: too much could go with them.</summary>
    public static Block? ForWindow(Happening h, string? behind)
    {
        if (h.Who is not { Path: { } path } w || !h.Sure) return null;
        if (IsConsole(h.Class))
            return w.Exe.Equals("WindowsTerminal.exe", StringComparison.OrdinalIgnoreCase) || behind == null && string.IsNullOrEmpty(w.Command) ? null
                : new() { Kind = BlockKind.HideWindow, Name = behind == null ? w.Name : $"{w.Name} ({behind})", Target = path, Window = "console", Behind = behind ?? "", Command = behind == null ? w.Command! : "" };
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (h.Class.Length == 0 || Browsers.Contains(w.Exe) || path.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)) return null;
        return new() { Kind = h.Kind == Kind.WindowVanished ? BlockKind.HideWindow : BlockKind.CloseWindow, Name = w.Name, Target = path, Window = Plain(h.Class), Title = Digits().Replace(h.Title, "#"), Width = h.Width, Height = h.Height };
    }

    /// <summary>Some programs put a new number into the name of a window class at every start.</summary>
    static string Plain(string cls) => Changing().Replace(cls, "#");

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F-]{27}|[0-9a-fA-F]{6,}")] private static partial Regex Changing();
    [GeneratedRegex("[0-9]+")] private static partial Regex Digits();

    internal bool AnyWindow { get { lock (_lock) return options.Blocked.Exists(b => b.On && b.Kind is (BlockKind.HideWindow or BlockKind.CloseWindow)); } }

    /// <summary>Hides or closes a window when the user blocked exactly this one.</summary>
    internal bool Take(nint window, string? path, string cls, string title, int width, int height, Func<string?> behind, string? command)
    {
        if (path == null) return false;
        lock (_lock)
        {
            var b = options.Blocked.Find(b => b.On && b.Kind is (BlockKind.HideWindow or BlockKind.CloseWindow) && b.Target.Equals(path, StringComparison.OrdinalIgnoreCase)
                && (IsConsole(cls) ? b.Window == "console" && b.Behind == (behind() ?? "") && (b.Behind.Length > 0 || b.Command == command)
                    : b.Window == Plain(cls) && b.Title == Digits().Replace(title, "#") && Near(width, b.Width) && Near(height, b.Height)));
            if (b is not { On: true }) return false;
            _handled.RemoveAll(x => DateTime.Now - x.Time > TimeSpan.FromMinutes(65));
            _handled.Add((window, DateTime.Now));
            if (b.Kind == BlockKind.HideWindow) { ShowWindowAsync(window, 0); _hidden.RemoveWhere(x => !IsWindow(x.Window)); _hidden.Add((window, b)); }
            else PostMessage(window, 0x10, 0, 0);
            return true;
        }

        static bool Near(int a, int b) => Math.Abs(a - b) <= Math.Max(a, b) / 4;
    }

    /// <summary>What was done here is not news for the user.</summary>
    internal bool Handled(Happening h) { lock (_lock) return h.Window != 0 && _handled.Exists(x => x.Window == h.Window && (x.Time - h.Time).Duration() < TimeSpan.FromSeconds(6)); }

    void ShowAgain(Block b)
    {
        foreach (var (window, by) in _hidden.Where(x => x.By == b).ToList())
        {
            if (IsWindow(window)) ShowWindowAsync(window, 4);
            _hidden.Remove((window, by));
        }
    }

    [System.Runtime.InteropServices.DllImport("user32")] static extern bool ShowWindowAsync(nint h, int how);
    [System.Runtime.InteropServices.DllImport("user32", EntryPoint = "PostMessageW")] static extern bool PostMessage(nint h, uint m, nint w, nint l);
    [System.Runtime.InteropServices.DllImport("user32")] static extern bool IsWindow(nint h);
}
