namespace WhoDidThat.Core;

/// <summary>
/// Windows plays its own sounds for other programs and does not say for which. A notification or a window that
/// came at the same moment usually tells. Pure logic, no Windows calls.
/// </summary>
public static class SystemSoundSource
{
    public static (string? Name, string Why) Find(DateTime sound, IEnumerable<Note> notifications, IEnumerable<Happening> around)
    {
        var note = notifications.Where(n => n.Time > sound.AddSeconds(-2) && n.Time < sound.AddSeconds(0.5))
            .OrderBy(n => (n.Time - sound).Duration()).FirstOrDefault();
        if (note != null) return (note.App, "notification");
        var window = around.Where(h => h.Kind == Kind.WindowOpened && h.Who != null && (h.Time - sound).Duration() < TimeSpan.FromSeconds(0.7))
            .MinBy(h => (h.Time - sound).Duration());
        return window != null ? (window.Who!.Name, "window") : (null, "unknown");
    }
}
