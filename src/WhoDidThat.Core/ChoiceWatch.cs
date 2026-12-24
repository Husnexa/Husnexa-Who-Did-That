using System.Runtime.InteropServices;

namespace WhoDidThat.Core;

/// <summary>
/// Knows when the user last chose something: a mouse button, or one of the keys that open windows (Ctrl, Alt, Win, Tab, Enter,
/// Esc, Delete, Print Screen, the menu key and F1 to F12). Windows reports the mouse buttons, however short the click. The keys
/// are asked for one by one: there is no keyboard hook, no keyboard report, and typed letters are never seen.
/// </summary>
public sealed unsafe class ChoiceWatch
{
    static readonly int[] Buttons = [0x01, 0x02, 0x04, 0x05, 0x06], Switches = [0x12, 0x5B, 0x5C, 0x2C],
        Inside = [0x09, 0x0D, 0x11, 0x2E, 0x5D, .. Enumerable.Range(0x70, 12)];
    const int AnyButtonDown = 0x0001 | 0x0004 | 0x0010 | 0x0040 | 0x0100;
    readonly (long Tick, int Where)[] _last = new (long, int)[256];
    int _count;
    volatile bool _mouse;

    public void Sample()
    {
        // The mouse is only asked for when Windows does not report it.
        if (!_mouse && Pressed(Buttons)) Chosen(UnderMouse());
        bool esc = GetAsyncKeyState(0x1B) != 0, keys = Pressed(Inside);
        // Ctrl + Shift + Esc is for Windows, not for the program in front.
        if (Pressed(Switches) || esc && GetAsyncKeyState(0x11) < 0) Chosen(0);
        else if (keys || esc) Chosen(ProgramOf(GetForegroundWindow()));
    }

    static bool Pressed(int[] keys)
    {
        bool any = false;
        foreach (int k in keys) any |= GetAsyncKeyState(k) != 0;
        return any;
    }

    /// <param name="ago">How long ago it really happened. Keys are only looked at every 25 ms.</param>
    void Chosen(int where, int ago = 25) { lock (_last) _last[_count++ % _last.Length] = (Environment.TickCount64 - ago, where); }

    /// <summary>For the probe: as if the user had just clicked in this program.</summary>
    public void Pretend(int program) => Chosen(program, 0);

    /// <summary>
    /// The last choice before a moment, and the program that was clicked (0 when the user was switching between windows).
    /// What the user clicks after a window has opened did not open it.
    /// </summary>
    public (TimeSpan Since, int Where) Before(DateTime moment)
    {
        long at = Environment.TickCount64 - (long)(DateTime.Now - moment).TotalMilliseconds;
        lock (_last)
            for (int i = _count - 1; i >= 0 && i >= _count - _last.Length; i--)
                if (_last[i % _last.Length] is var c && c.Tick <= at + 16) return (TimeSpan.FromMilliseconds(Math.Max(0, at - c.Tick)), c.Where);
        return (TimeSpan.FromDays(1), 0);
    }

    static int UnderMouse() => GetCursorPos(out long p) ? ProgramOf(WindowFromPoint(p)) : 0;
    static int ProgramOf(nint window) { GetWindowThreadProcessId(window, out int pid); return pid; }

    public TimeSpan Since => Before(DateTime.Now).Since;

    /// <summary>How long the user has touched neither mouse nor keyboard. Windows tells only the moment, not what it was.</summary>
    public Func<TimeSpan> SinceInput { get; set; } = () =>
    {
        var last = new LastInput { Size = 8 };
        return GetLastInputInfo(ref last) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - last.Tick)) : TimeSpan.MaxValue;
    };

    struct LastInput { public uint Size, Tick; }
    [DllImport("user32")] static extern bool GetLastInputInfo(ref LastInput last);

    /// <summary>Asks for the mouse only. Call it on a thread with a message loop and pass its messages to Take.</summary>
    public bool ListenToMouse()
    {
        nint window = CreateWindowEx(0, "Static", null, 0, 0, 0, 0, 0, -3, 0, 0, 0);
        if (window == 0) return false;
        var mouse = new Device { Page = 1, Usage = 2, Flags = 0x100, Window = window };
        return _mouse = RegisterRawInputDevices(&mouse, 1, (uint)sizeof(Device));
    }

    /// <summary>Handles a WM_INPUT message.</summary>
    public void Take(nint input, uint time)
    {
        byte* data = stackalloc byte[128];
        uint size = 128;
        // Header of 24 bytes, whose first number is 0 for a mouse; the button flags stand 4 bytes after it.
        if (GetRawInputData(input, 0x10000003, data, &size, 24) == uint.MaxValue || *(uint*)data != 0) return;
        if ((*(ushort*)(data + 28) & AnyButtonDown) != 0) Chosen(UnderMouse(), (int)Math.Min(unchecked((uint)Environment.TickCount - time), 5000));
    }

    struct Device { public ushort Page, Usage; public uint Flags; public nint Window; }

    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] static extern bool GetCursorPos(out long p);
    [DllImport("user32")] static extern nint WindowFromPoint(long p);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32")] static extern bool RegisterRawInputDevices(Device* devices, uint count, uint size);
    [DllImport("user32")] static extern uint GetRawInputData(nint input, uint what, void* data, uint* size, uint header);
    [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW")]
    static extern nint CreateWindowEx(uint ex, string cls, string? title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint module, nint data);
}
