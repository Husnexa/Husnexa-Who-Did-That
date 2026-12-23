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
        try { return JsonSerializer.Deserialize<Options>(File.ReadAllText(file ?? FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public bool Save(string? file = null)
    {
        file ??= FilePath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
