namespace WhoDidThat.Core;

/// <summary>Decides whether a window came to the front because of the user. Pure logic, no Windows calls.</summary>
public static class FocusJudge
{
    /// <summary>So soon after a click a window counts as its result, unless another program shows it.</summary>
    public static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(700);

    /// <param name="sinceChoice">Time since a mouse button or one of the keys that open windows.</param>
    /// <param name="previousGone">The window that was in front has closed, hidden or been minimized.</param>
    /// <param name="wanted">The user has just opened the program, or is working in it.</param>
    public static Kind Judge(TimeSpan sinceChoice, bool previousGone, bool wanted)
    {
        if (sinceChoice < Moment) return Kind.FocusByUser;
        if (previousGone) return Kind.FocusFellBack;
        return wanted ? Kind.FocusByUser : Kind.FocusTaken;
    }
}
