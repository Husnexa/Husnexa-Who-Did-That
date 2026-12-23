using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WhoDidThat.Core;

/// <summary>
/// Reads Windows' own record of calls between programs (event tracing, only the ALPC part): who sent and who received a
/// message, not what was in it. Live it needs administrator rights; a recorded file does not. Nothing is written to disk.
/// </summary>
public sealed unsafe class CallTrace : IDisposable
{
    const string Name = "Who Did That";
    static readonly Guid Alpc = new("45d8cccd-539f-4b72-a8b7-5c683142609a");

    readonly AskerJudge _judge;
    readonly EventCallback _callback;
    readonly nint _reader, _name;
    readonly ulong _handle;
    readonly bool _live;

    /// <param name="file">A recorded file, or null to listen live.</param>
    public CallTrace(AskerJudge judge, string? file = null)
    {
        _judge = judge;
        _callback = Take;
        _live = file == null;
        if (_live)
        {
            // One that a killed listener left behind would block the name.
            Control(1);
            Begin();
        }
        _name = Marshal.StringToHGlobalUni(file ?? Name);
        _reader = Marshal.AllocHGlobal(448);
        new Span<byte>((void*)_reader, 448).Clear();
        *(nint*)(_reader + (_live ? 8 : 0)) = _name;
        *(uint*)(_reader + 28) = 0x10000000 | (_live ? 0x100u : 0);
        *(nint*)(_reader + 424) = Marshal.GetFunctionPointerForDelegate(_callback);
        _handle = OpenTrace(_reader);
        if (_handle != ulong.MaxValue) return;
        int error = Marshal.GetLastWin32Error();
        if (_live) Control(1);
        throw new Win32Exception(error);
    }

    /// <summary>Hands on the calls until the file ends or <see cref="Dispose"/> is called.</summary>
    public void Run() { ulong h = _handle; ProcessTrace(&h, 1, 0, 0); }

    /// <summary>A session of its own, so it does not disturb other tools that listen to Windows.</summary>
    static void Begin()
    {
        byte* p = stackalloc byte[Size];
        Fill(p);
        *(uint*)(p + 48) = 64;          // KB in one buffer
        *(uint*)(p + 64) = 0x02000110;  // live, a session for events of the system, times in ms
        *(uint*)(p + 68) = 200;         // hand over at least this often
        *(uint*)(p + 72) = 0x00100000;  // ALPC only
        int error = StartTrace(out _, Name, p);
        if (error != 0) throw new Win32Exception(error);
    }

    static void Control(uint what) { byte* p = stackalloc byte[Size]; Fill(p); ControlTrace(0, Name, p, what); }

    const int Size = 120 + 512;
    static void Fill(byte* p)
    {
        new Span<byte>(p, Size).Clear();
        *(uint*)p = Size;
        *(uint*)(p + 40) = 1;           // exact clock
        *(uint*)(p + 44) = 0x20000;     // a trace session
        *(uint*)(p + 116) = 120;        // where Windows may write the name
    }

    void Take(byte* e)
    {
        if (*(Guid*)(e + 24) != Alpc || *(ushort*)(e + 86) < 4) return;
        byte what = e[45];
        if (what is not (33 or 34)) return;
        uint message = **(uint**)(e + 96);
        int thread = *(int*)(e + 8), pid = *(int*)(e + 12);
        long time = *(long*)(e + 16);
        if (what == 33) _judge.Sent(message, pid, thread, time); else _judge.Received(message, pid, thread, time);
    }

    public void Dispose()
    {
        if (_live) Control(1);
        CloseTrace(_handle);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void EventCallback(byte* e);
    [DllImport("advapi32", EntryPoint = "StartTraceW", CharSet = CharSet.Unicode)] static extern int StartTrace(out ulong h, string name, byte* p);
    [DllImport("advapi32", EntryPoint = "ControlTraceW", CharSet = CharSet.Unicode)] static extern int ControlTrace(ulong h, string name, byte* p, uint what);
    [DllImport("advapi32", EntryPoint = "OpenTraceW", SetLastError = true)] static extern ulong OpenTrace(nint file);
    [DllImport("advapi32")] static extern int ProcessTrace(ulong* h, uint count, nint from, nint to);
    [DllImport("advapi32")] static extern int CloseTrace(ulong h);
}
