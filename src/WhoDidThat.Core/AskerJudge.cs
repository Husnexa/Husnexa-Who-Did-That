namespace WhoDidThat.Core;

/// <summary>
/// Finds out who asked Windows' own player for a sound, from the calls between programs. Windows reports of each call only
/// who sent and who received it, never what it said. Many programs call the player's process for other things and get
/// their answer at once. The one that asked for a sound is still being served when the player turns to the sound service.
/// A program can also play a sound of Windows by itself. Then it opens the sound service at that moment, with a dozen or
/// more calls at once after a silence. Times are in ticks of 100 ns. Pure logic, no Windows calls.
/// </summary>
public sealed class AskerJudge(Action<int, long, bool> found)
{
    const long Longest = 5_000_000, Together = 500_000, Silence = 10_000_000;
    const int Opening = 12;

    readonly Dictionary<uint, (int Pid, long Time)> _sent = [];
    readonly Dictionary<int, (int Pid, long Time)> _served = [];
    readonly Dictionary<int, (long First, long Last, int Count)> _opening = [];

    /// <summary>The process that plays the sounds of Windows, and the service it plays them through.</summary>
    public int Player { get; set; }
    public int SoundService { get; set; }

    public void Sent(uint message, int pid, int thread, long time)
    {
        if (_sent.Count > 20000) _sent.Clear();
        _sent[message] = (pid, time);
        // The thread answers or goes on to something else, so its last caller has been served.
        if (pid == Player) _served.Remove(thread);
    }

    public void Received(uint message, int pid, int thread, long time)
    {
        if (!_sent.Remove(message, out var from) || Player == 0) return;
        if (pid == Player && from.Pid != Player && from.Pid != SoundService && from.Pid > 4) _served[thread] = from;
        if (pid == SoundService && from.Pid != Player && from.Pid != SoundService && from.Pid > 4) Opens(from.Pid, from.Time);
        bool turns = pid == SoundService && from.Pid == Player || pid == Player && from.Pid == SoundService;
        if (!turns || _served.Count == 0) return;
        foreach (var (caller, asked) in _served.Values) if (time - asked < Longest) found(caller, asked, true);
        _served.Clear();
    }

    /// <summary>Volume controls call the service all the time. Only calls after a silence are the beginning of a sound.</summary>
    void Opens(int pid, long time)
    {
        if (_opening.Count > 500) _opening.Clear();
        var x = _opening.GetValueOrDefault(pid);
        if (time - x.Last > Silence) x = (time, time, 0);
        x = (x.First, time, time - x.First < Together ? x.Count + 1 : x.Count);
        _opening[pid] = x;
        if (x.Count != Opening) return;
        _opening[pid] = x with { Count = Opening + 1 };
        found(pid, x.First, false);
    }
}
