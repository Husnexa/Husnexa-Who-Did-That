using System.Text.Json;

namespace WhoDidThat.Core;

/// <summary>Everything the user can switch on and off. Kept in one small file on this PC.</summary>
public sealed class Options
{
    public bool Sounds { get; set; } = true;
    public bool WindowsSounds { get; set; } = true;
    /// <summary>The exact name behind a sound of Windows. Needs a permission of Windows, so it is off until the user wants it.</summary>
    public bool ExactNames { get; set; }
    public bool VanishedWindows { get; set; } = true;
    public bool FocusTaken { get; set; } = true;
    public bool Popups { get; set; } = true;
    public bool Notifications { get; set; } = true;
    /// <summary>Reads one more field of browser notifications, the address of the website.</summary>
    public bool WebsiteNames { get; set; } = true;
    public bool Shortcut { get; set; } = true;
    /// <summary>Which keys: empty is Ctrl + Alt + W, which types a letter on some keyboards.</summary>
    public string Keys { get; set; } = "";
    /// <summary>In which folder each known program lives, so that another one with the same name is not taken for it.</summary>
    public Dictionary<string, List<string>> KnownPlaces { get; set; } = [];
    /// <summary>The card comes up by itself for a program that is not in <see cref="Known"/>.</summary>
    public bool ShowUnknown { get; set; }
    /// <summary>How many seconds the card stays that came up by itself.</summary>
    public int CardSeconds { get; set; } = 6;
    /// <summary>Names of programs and websites the user knows.</summary>
    public List<string> Known { get; set; } = [];
    /// <summary>"Light" or "Dark". Empty follows Windows.</summary>
    public string Theme { get; set; } = "";
    /// <summary>Asks the releases page for a newer version, the only time the app uses the internet.</summary>
    public bool Updates { get; set; } = true;
    /// <summary>The newer version the card has told about, and when.</summary>
    public string ToldVersion { get; set; } = "";
    public DateTime ToldOn { get; set; }
    /// <summary>Empty follows Windows.</summary>
    public string Language { get; set; } = "";
    public int Minutes { get; set; } = 10;
    public List<Block> Blocked { get; set; } = [];

    public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Who Did That", "options.json");

    public static Options Load(string? file = null)
    {
        try { return Whole(JsonSerializer.Deserialize<Options>(File.ReadAllText(file ?? FilePath)) ?? new()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    /// <summary>Held while the options are written or the blocks change, which happens on several threads.</summary>
    internal readonly object Gate = new();

    /// <summary>A file that was changed by hand or by something else must not stop the app.</summary>
    static Options Whole(Options o)
    {
        (o.Theme, o.Language, o.ToldVersion, o.Keys) = (o.Theme ?? "", o.Language ?? "", o.ToldVersion ?? "", o.Keys ?? "");
        o.Minutes = Math.Clamp(o.Minutes, 1, 60);
        o.CardSeconds = Math.Clamp(o.CardSeconds, 2, 120);
        o.Known = (o.Known ?? []).Where(k => k != null).ToList();
        o.KnownPlaces = (o.KnownPlaces ?? []).Where(p => p.Value != null).ToDictionary(p => p.Key, p => p.Value.Where(x => x != null).ToList());
        o.Blocked = (o.Blocked ?? []).Where(b => b != null).ToList();
        foreach (var b in o.Blocked)
        {
            (b.Name, b.Target, b.Window, b.Title, b.Behind, b.Command) = (b.Name ?? "", b.Target ?? "", b.Window ?? "", b.Title ?? "", b.Behind ?? "", b.Command ?? "");
            b.Hidden = (b.Hidden ?? []).Where(h => h != null).ToList();
            // Up to 1.5.3 the command line itself was kept.
            if (b.Command.Length > 0 && b.Command[0] != '#') b.Command = Blocks.Fingerprint(b.Command);
        }
        return o;
    }

    public bool Save(string? file = null)
    {
        file ??= FilePath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            lock (Gate)
            {
                // Written beside it first, so a power cut never leaves half a file.
                File.WriteAllText(file + ".new", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(file + ".new", file, true);
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
