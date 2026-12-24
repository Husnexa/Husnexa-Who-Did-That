namespace WhoDidThat.Core;

/// <summary>Decides when the card comes up by itself: for a program that has a name and that the user has not ticked as known.</summary>
public sealed class Alerts(Options options)
{
    static readonly TimeSpan Fresh = TimeSpan.FromSeconds(6), Rest = TimeSpan.FromMinutes(2);
    readonly Dictionary<string, DateTime> _told = [];

    /// <summary>A website also stands for its parts: facebook.com for www.facebook.com.</summary>
    public static bool Knows(Options o, string? name) => name != null && o.Known.Exists(k => name.Equals(k, StringComparison.OrdinalIgnoreCase)
        || Site(k) != null && Site(name) != null && name.EndsWith("." + k, StringComparison.OrdinalIgnoreCase));

    /// <summary>The website in what was typed or pasted, or null when it is none.</summary>
    public static string? Site(string typed)
    {
        string t = typed.Trim().ToLowerInvariant();
        int scheme = t.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) t = t[(scheme + 3)..];
        t = t.Split('/', '?', '#', ':')[0];
        if (t.StartsWith("www.", StringComparison.Ordinal)) t = t[4..];
        return System.Text.RegularExpressions.Regex.IsMatch(t, @"^([\p{L}\d]([\p{L}\d-]*[\p{L}\d])?\.)+\p{L}{2,}$") && !t.EndsWith(".exe", StringComparison.Ordinal) ? t : null;
    }

    /// <summary>The program itself, or the one that started a helper such as PowerShell.</summary>
    public static bool Knows(Options o, Answer a) => Knows(o, a.Who, a.Program) || Knows(o, a.Behind, a.BehindProgram) || Knows(o, Installed.StoreName(a.Program));

    static bool Knows(Options o, string? name, string? program) => Knows(o, name) && !IsElsewhere(o, name!, program);

    /// <summary>It has the name of a program the user knows, but is another file.</summary>
    public static bool Pretends(Options o, Answer a) => !Knows(o, a) && (Knows(o, a.Who) || Knows(o, a.Behind));

    static bool IsElsewhere(Options o, string name, string? program) =>
        program != null && o.KnownPlaces.TryGetValue(name.ToUpperInvariant(), out var places) && places.Count > 0
        && Place(program) is var here && !places.Exists(p => (here + "\\").StartsWith(p + "\\", StringComparison.Ordinal));

    /// <summary>The folder without its numbers, because many programs move to a new one with each version.</summary>
    static string Place(string program) => System.Text.RegularExpressions.Regex.Replace(Path.GetDirectoryName(program) ?? program, @"\d+(\.\d+)*", "#").ToUpperInvariant();

    /// <summary>What the user presses at an answer: known, or no longer known.</summary>
    public static void Set(Options o, Answer a, bool known) => Set(o, a.Behind ?? a.Who, known, a.Behind != null ? a.BehindProgram : a.Program);

    /// <param name="program">Its file, when it is certain. Without one the place is noted when the program first does something.</param>
    public static void Set(Options o, string name, bool known, string? program = null)
    {
        // A new list, because the old one may be being written on another thread.
        var now = o.Known.Where(k => !k.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (known) now.Add(name);
        o.Known = now;
        if (!known) o.KnownPlaces = o.KnownPlaces.Where(p => p.Key != name.ToUpperInvariant()).ToDictionary();
        else if (program != null) Note(o, name, program);
    }

    static void Note(Options o, string name, string program)
    {
        string key = name.ToUpperInvariant();
        o.KnownPlaces = new(o.KnownPlaces) { [key] = [.. o.KnownPlaces.GetValueOrDefault(key) ?? [], Place(program)] };
    }

    /// <summary>Notes where a known program lives, the first time it does something.</summary>
    /// <returns>True when there is something new to save.</returns>
    public static bool Learn(Options o, IEnumerable<Answer> answers)
    {
        bool any = false;
        foreach (var a in answers.Where(a => a.Certainty == Certainty.Sure))
            foreach (var (name, program) in new[] { (a.Who, a.Program), (a.Behind, a.BehindProgram) })
                if (name != null && program != null && o.Known.Exists(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) && !o.KnownPlaces.ContainsKey(name.ToUpperInvariant()))
                {
                    Note(o, name, program);
                    any = true;
                }
        return any;
    }

    /// <param name="answers">What happened, the newest first.</param>
    /// <param name="inFront">The program the user is working in. Its sounds are no riddle.</param>
    public Answer? Next(IReadOnlyCollection<Answer> answers, DateTime now, string? inFront)
    {
        if (!options.ShowUnknown) return null;
        foreach (string old in _told.Where(t => now - t.Value > Rest).Select(t => t.Key).ToList()) _told.Remove(old);
        // A guess is no reason to disturb anyone, and what came right after a click was most likely wanted.
        var next = answers.FirstOrDefault(a => a.Certainty is (Certainty.Sure or Certainty.Probable) && now - a.Time < Fresh && !a.AfterClick
            && !Knows(options, a) && !Belongs(a) && !(a.Kind is Kind.Sound or Kind.SystemSound && a.Program != null && a.Program.Equals(inFront, StringComparison.OrdinalIgnoreCase)) && !_told.ContainsKey(a.Who));
        if (next != null) _told[next.Who] = now;
        return next;

        // The sound of a browser notification carries the name of the browser. The website decides.
        bool Belongs(Answer a)
        {
            if (a.Kind != Kind.SystemSound) return false;
            var near = answers.Where(n => n.Kind == Kind.Notification && (n.Time - a.Time).Duration() < TimeSpan.FromSeconds(3)).ToList();
            return near.Count > 0 && near.All(n => Knows(options, n));
        }
    }
}
