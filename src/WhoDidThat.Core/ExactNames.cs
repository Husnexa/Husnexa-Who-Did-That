using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace WhoDidThat.Core;

/// <summary>
/// Optional: the exact name behind a sound of Windows. Only an administrator may read <see cref="CallTrace"/>, so the app
/// itself stays without those rights and starts a second, small copy of itself that has them, after Windows has asked the
/// user. That copy takes no orders. It hands back a process number and a time for each sound, and ends with the app.
/// </summary>
public sealed class ExactNames(Action<int, DateTime, bool> found) : IDisposable
{
    public const string Argument = "--listen";

    readonly object _lock = new();
    NamedPipeServerStream? _pipe;
    Process? _copy;
    volatile bool _on, _asking;

    internal string Program = Environment.ProcessPath!;

    public bool On => _on;
    public bool Asking => _asking;

    /// <summary>Asks Windows for the permission and waits for the answer, so not for the thread of the window.</summary>
    public bool Start()
    {
        lock (_lock)
        {
            if (_on) return true;
            _asking = true;
            NamedPipeServerStream? pipe = null;
            try
            {
                string id = Guid.NewGuid().ToString("N");
                pipe = Open(id);
                var p = Process.Start(new ProcessStartInfo(Program, $"{Argument} {id}") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                if (p == null) return Fail(pipe);
                using var late = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                pipe.WaitForConnectionAsync(late.Token).GetAwaiter().GetResult();
                // Only the copy that was just started may tell names.
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out int client) || client != p.Id) return Fail(pipe);
                var ready = new byte[1];
                if (pipe.ReadAsync(ready, late.Token).AsTask().GetAwaiter().GetResult() != 1 || ready[0] != 1) return Fail(pipe);
                (_pipe, _copy) = (pipe, p);
                _on = true;
                new Thread(() => Read(pipe)) { IsBackground = true, Name = "exact names" }.Start();
                return true;
            }
            // "No" to the question of Windows also ends here.
            catch (Exception e) when (e is Win32Exception or IOException or OperationCanceledException or UnauthorizedAccessException or InvalidOperationException) { return Fail(pipe); }
            finally { _asking = false; }
        }
    }

    static bool Fail(NamedPipeServerStream? pipe) { pipe?.Dispose(); return false; }

    static NamedPipeServerStream Open(string id)
    {
        // On a PC where somebody else gives the permission, the copy runs under that administrator's name.
        var who = new PipeSecurity();
        who.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        who.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName(id), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, who);
    }

    static string PipeName(string id) => "WhoDidThat." + id;

    void Read(NamedPipeServerStream pipe)
    {
        var b = new byte[13];
        try
        {
            while (true)
            {
                pipe.ReadExactly(b);
                long time = BitConverter.ToInt64(b, 4);
                if (time > 0 && time < DateTime.MaxValue.ToFileTime()) found(BitConverter.ToInt32(b), DateTime.FromFileTime(time), b[12] == 1);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        if (_pipe == pipe) _on = false;
        pipe.Dispose();
    }

    public void Stop() { _on = false; _pipe?.Dispose(); }

    /// <summary>Waits until the copy is gone, so that an update or uninstall finds the program file free.</summary>
    public void Dispose()
    {
        Stop();
        try { _copy?.WaitForExit(3000); } catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
    }

    /// <summary>The copy with administrator rights. It only listens and tells, and never acts on what the app sends.</summary>
    public static int Listen(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return 2;
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName(id), PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
            pipe.Connect(5000);
            var judge = new AskerJudge((pid, time, asked) =>
            {
                var b = new byte[13];
                BitConverter.TryWriteBytes(b, pid);
                BitConverter.TryWriteBytes(b.AsSpan(4), time);
                b[12] = (byte)(asked ? 1 : 0);
                try { pipe.Write(b); } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            }) { Player = Player(), SoundService = SoundService() };
            using var trace = new CallTrace(judge);
            new Thread(trace.Run) { IsBackground = true }.Start();
            // Windows starts the player anew after a sign-in or a crash.
            using var again = new Timer(_ => { if (!Alive(judge.Player)) judge.Player = Player(); judge.SoundService = SoundService(); }, null, 5000, 5000);
            pipe.WriteByte(1);
            // The app never writes, so this returns when the app has ended or was switched off.
            try { _ = pipe.ReadByte(); } catch (IOException) { }
            return 0;
        }
        catch (Exception e) when (e is Win32Exception or IOException or TimeoutException or UnauthorizedAccessException) { return 1; }
    }

    static bool Alive(int pid)
    {
        if (pid == 0) return false;
        try { using var p = Process.GetProcessById(pid); return p.ProcessName.Equals("taskhostw", StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
    }

    /// <summary>The taskhostw.exe of this user that has the sound player of Windows loaded.</summary>
    public static int Player()
    {
        using var me = Process.GetCurrentProcess();
        int found = 0;
        foreach (var p in Process.GetProcessesByName("taskhostw"))
            using (p)
                try { if (p.SessionId == me.SessionId && p.Modules.Cast<ProcessModule>().Any(m => m.ModuleName.Equals("PlaySndSrv.dll", StringComparison.OrdinalIgnoreCase))) found = p.Id; }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
        return found;
    }

    public static int SoundService()
    {
        nint manager = OpenSCManager(null, null, 1), service = manager == 0 ? 0 : OpenService(manager, "Audiosrv", 4);
        var status = new int[9];
        bool ok = service != 0 && QueryServiceStatusEx(service, 0, status, 36, out _);
        if (service != 0) CloseServiceHandle(service);
        if (manager != 0) CloseServiceHandle(manager);
        return ok ? status[7] : 0;
    }

    [DllImport("kernel32")] static extern bool GetNamedPipeClientProcessId(nint pipe, out int pid);
    [DllImport("advapi32", CharSet = CharSet.Unicode, EntryPoint = "OpenSCManagerW")] static extern nint OpenSCManager(string? machine, string? database, int access);
    [DllImport("advapi32", CharSet = CharSet.Unicode, EntryPoint = "OpenServiceW")] static extern nint OpenService(nint manager, string name, int access);
    [DllImport("advapi32")] static extern bool QueryServiceStatusEx(nint service, int level, int[] status, int size, out int needed);
    [DllImport("advapi32")] static extern bool CloseServiceHandle(nint h);
}
