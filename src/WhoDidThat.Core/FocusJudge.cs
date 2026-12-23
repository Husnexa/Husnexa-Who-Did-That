namespace WhoDidThat.Core;

/// <summary>Decides whether a window came to the front because of the user. Pure logic, no Windows calls.</summary>
public static class FocusJudge
{
    /// <summary>So soon after a click a window counts as its result, unless another program shows it.</summary>
    public static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(700);

    /// <param name="sinceChoice">Time since a mouse button, Alt, Win, Tab or Enter.</param>
    /// <param name="previousGone">The window that was in front has closed, hidden or been minimized.</param>
    /// <param name="startedAfterChoice">The program began within moments of such a press, so the user probably opened it.</param>
    public static Kind Judge(TimeSpan sinceChoice, bool previousGone, bool startedAfterChoice)
    {
        if (sinceChoice < Moment) return Kind.FocusByUser;
        if (previousGone) return Kind.FocusFellBack;
        return startedAfterChoice ? Kind.FocusByUser : Kind.FocusTaken;
    }
}
