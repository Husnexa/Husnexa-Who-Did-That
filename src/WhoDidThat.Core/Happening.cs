namespace WhoDidThat.Core;

public enum Kind { Sound, SystemSound, Notification, WindowOpened, WindowVanished, FocusTaken, FocusByUser, FocusFellBack }

/// <summary>One thing that happened on the PC, and the program behind it.</summary>
public sealed record Happening(DateTime Time, Kind Kind, ProcessFacts? Who, string Detail, double Seconds = 0)
{
    public nint Window { get; init; }
    public string Title { get; init; } = "";
    public string Class { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }

    /// <summary>The user had not clicked or pressed anything just before.</summary>
    public bool Uninvited { get; init; }

    /// <summary>It came to the front right after a click or key in another program. That may or may not have been the user's wish.</summary>
    public bool AfterChoice { get; init; }

    /// <summary>The user was working with this very program, so the window may well be the answer to something slow.</summary>
    public bool InUse { get; init; }

    /// <summary>A small window without a title bar, over all others in a corner of the screen, the way adverts come.</summary>
    public bool Corner { get; init; }

    /// <summary>False when the program was worked out from what happened around it, not read directly.</summary>
    public bool Sure { get; init; } = true;

    /// <summary>For a sound of Windows itself: the programs that may have asked for it, most likely first.</summary>
    public IReadOnlyList<Suspect> Suspects { get; init; } = [];
}
