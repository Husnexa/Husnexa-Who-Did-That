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
    public static bool Knows(Options o, Answer a) => Knows(o, a.Who) || Knows(o, a.Behind) || Knows(o, Installed.StoreName(a.Program));

    public static void Set(Options o, string name, bool known)
    {
        // A new list, because the old one may be being written on another thread.
        var now = o.Known.Where(k => !k.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (known) now.Add(name);
        o.Known = now;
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
