using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WhoDidThat.Core;

/// <summary>Reads the loudness meter Windows keeps for each program. No sound is recorded.</summary>
public sealed class SoundWatch(ProcessTable processes, Action<Happening> report, Blocks? blocks = null)
{
    sealed class Session
    {
        public required IAudioMeterInformation Meter;
        public int Pid;
        public bool System;
        public DateTime Began, LastLoud;
        public bool Loud;
        public Starts? Starts;
        public string? Path;
        public string Device = "";
        public bool Muted;
    }

    const float Threshold = 0.0005f;
    static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(400);
    readonly Dictionary<string, Session> _sessions = [];
    volatile bool _changed;
    /// <summary>Programs whose sound was cut off because its device went away.</summary>
    readonly Dictionary<int, DateTime> _cut = [];
    readonly Devices _devices = new();
    bool _all, _lifting;

    /// <summary>Replaced by the probe only.</summary>
    internal Func<IMMDeviceEnumerator> Open { get; init; } = () => (IMMDeviceEnumerator)new MMDeviceEnumerator();

    public volatile bool Enabled = true;

    /// <summary>A sound of Windows is about to be heard. Comes some 30 ms before it.</summary>
    public event Action? SystemStarts;

    public string? Error { get; private set; }

    /// <summary>What really leaves the PC, all programs together. Only the probe asks for it.</summary>
    public static Func<float> Output()
    {
        ((IMMDeviceEnumerator)new MMDeviceEnumerator()).EnumAudioEndpoints(0, 1, out var devices);
        devices.GetCount(out int count);
        var meters = new List<IAudioMeterInformation>();
        for (int i = 0; i < count; i++)
        {
            devices.Item(i, out var device);
            var iid = typeof(IAudioMeterInformation).GUID;
            device.Activate(ref iid, 23, 0, out object o);
            meters.Add((IAudioMeterInformation)o);
        }
        return () => meters.Max(m => m.GetPeakValue(out float p) == 0 ? p : 0);
    }

    public void LookAgain() => _changed = true;

    public void Run(CancellationToken stop)
    {
        var listeners = new Dictionary<string, (IAudioSessionManager2, Listener)>();
        var enumerator = Listen();
        long nextScan = 0;
        while (!stop.IsCancellationRequested)
        {
            if (!Enabled && blocks?.AnySound != true) { Thread.Sleep(300); continue; }
            if (_changed || Environment.TickCount64 >= nextScan)
            {
                _changed = false;
                nextScan = Environment.TickCount64 + 1000;
                try { Error = Scan(enumerator, listeners); }
                catch (Exception e) when (e is COMException or InvalidCastException)
                {
                    // The sound service of Windows was started again. What belonged to the old one is of no use.
                    Error = e.Message;
                    listeners.Clear();
                    try { enumerator = Listen(); } catch (COMException) { }
                }
            }
            try
            {
                MuteAll();
                if (Enabled) Sample();
            }
            // A headset that is pulled out just now. The next look finds what is left.
            catch (Exception e) when (e is COMException or InvalidCastException) { _changed = true; }
            Thread.Sleep(25);
        }
        _lifting = true;
        MuteAll();

        // Tells at once when a headset or loudspeaker comes or goes, instead of at the next look.
        IMMDeviceEnumerator Listen()
        {
            var e = Open();
            _devices.Changed = LookAgain;
            try { e.RegisterEndpointNotificationCallback(_devices); } catch (COMException) { }
            return e;
        }
    }

    /// <summary>Puts all sounds back without watching, for when the app itself is no longer running.</summary>
    public void Lift()
    {
        _lifting = true;
        try { Scan(Open(), []); }
        catch (COMException e) { Error = e.Message; }
        MuteAll();
    }

    /// <summary>The same switch as in the volume mixer, so the user can also find it there. What was silent before is left alone.</summary>
    void MuteAll()
    {
        if (blocks?.AnySound != true) return;
        foreach (var s in _sessions.Values)
        {
            if (blocks.ForSound(s.Path, s.System) is not { } b) continue;
            bool want = b.On && !_lifting;
            if (s.Muted == want && (want || !b.Changed)) continue;
            if (Turn(s.Meter, want, b)) s.Muted = want;
        }
        // Windows remembers the switch of a program that has closed. That is put back too, or it would stay silent for ever.
        foreach (var b in blocks.All.Where(b => b.Changed && (_lifting || !b.On)))
            if (b.Kind == BlockKind.WindowsSounds || b.Kind == BlockKind.Sound && Forget(b.Target)) blocks.Mark(b, false);
    }

    /// <summary>A program that has just begun: silent before its first tone, not only at the next look.</summary>
    void MuteNew(object session)
    {
        if (blocks?.AnySound != true || _lifting) return;
        ((IAudioSessionControl2)session).GetProcessId(out int pid);
        if (pid > 0 && blocks.ForSound(processes.Find(pid)?.Path, false) is { On: true } b) Turn(session, true, b);
    }

    bool Turn(object session, bool silent, Block b)
    {
        var volume = (ISimpleAudioVolume)session;
        var none = Guid.Empty;
        if (volume.GetMute(out int now) != 0) return false;
        if (silent == (now != 0) || !silent && !b.Changed) return true;
        if (volume.SetMute(silent ? 1 : 0, ref none) != 0) return false;
        if (silent) blocks!.Mark(b, true);
        return true;
    }

    /// <summary>Takes away only the note "this program is silent" that Windows keeps for each loudspeaker.</summary>
    static bool Forget(string path)
    {
        const string store = @"Software\Microsoft\Internet Explorer\LowRegistry\Audio\PolicyConfig\PropertyStore";
        try
        {
            using var all = Registry.CurrentUser.OpenSubKey(store);
            foreach (string name in all?.GetSubKeyNames() ?? [])
            {
                using var one = all!.OpenSubKey(name);
                if (one?.GetValue("") is not string whose || !whose.Contains(path[2..] + "%", StringComparison.OrdinalIgnoreCase)) continue;
                using var notes = Registry.CurrentUser.OpenSubKey($@"{store}\{name}\{{219ED5A0-9CBF-4F3A-B927-37C9E5C5F14F}}", true);
                notes?.DeleteValue("5", false);
            }
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return false; }
    }

    /// <summary>The meter also moves for a program that is silenced, but nobody hears that.</summary>
    static bool IsSilent(object session) => ((ISimpleAudioVolume)session).GetMute(out int muted) == 0 && muted != 0;

    /// <returns>What went wrong at one of the devices, or null. The others are still looked at.</returns>
    string? Scan(IMMDeviceEnumerator enumerator, Dictionary<string, (IAudioSessionManager2, Listener)> listeners)
    {
        enumerator.EnumAudioEndpoints(0, 1, out var devices);
        devices.GetCount(out int count);
        HashSet<string> present = [], working = [];
        string? error = null;
        for (int i = 0; i < count; i++)
        {
            string id = "";
            try
            {
                devices.Item(i, out var device);
                device.GetId(out id);
                Look(device, id);
                working.Add(id);
            }
            catch (Exception e) when (e is COMException or InvalidCastException) { error = e.Message; listeners.Remove(id); }
        }
        foreach (var gone in _sessions.Keys.Where(k => !present.Contains(k)).ToList())
            if (_sessions.Remove(gone, out var s) && s.Pid > 0 && !working.Contains(s.Device) && DateTime.Now - s.LastLoud < Moving) _cut[s.Pid] = s.LastLoud;
        return error;

        void Look(IMMDevice device, string id)
        {
            if (!listeners.TryGetValue(id, out var l))
            {
                var iid = typeof(IAudioSessionManager2).GUID;
                device.Activate(ref iid, 23, 0, out object o);
                l = ((IAudioSessionManager2)o, new Listener(session => { try { MuteNew(session); } catch (Exception e) when (e is COMException or InvalidCastException) { } _changed = true; }));
                l.Item1.RegisterSessionNotification(l.Item2);
                listeners[id] = l;
            }
            l.Item1.GetSessionEnumerator(out var list);
            list.GetCount(out int n);
            for (int j = 0; j < n; j++)
            {
                list.GetSession(j, out var control);
                var c2 = (IAudioSessionControl2)control;
                c2.GetSessionInstanceIdentifier(out string key);
                key = id + key;
                present.Add(key);
                if (_sessions.ContainsKey(key)) continue;
                c2.GetProcessId(out int pid);
                _sessions[key] = new() { Device = id, Meter = (IAudioMeterInformation)control, Pid = pid, System = c2.IsSystemSoundsSession() == 0 };
                if (pid > 0) _sessions[key].Path = processes.Find(pid)?.Path;
                if (_sessions[key].System) c2.RegisterAudioSessionNotification(_sessions[key].Starts = new Starts(() => SystemStarts?.Invoke()));
            }
        }
    }

    void Sample()
    {
        var now = DateTime.Now;
        _all = !_all;
        foreach (var s in _sessions.Values)
        {
            // Only the moment of a Windows sound has to be known that exactly.
            if (!s.System && !_all || s.Muted) continue;
            if (s.Meter.GetPeakValue(out float peak) != 0) continue;
            if (peak > Threshold)
            {
                s.LastLoud = now;
                if (s.Loud) continue;
                s.Loud = true;
                if (IsSilent(s.Meter)) continue;
                if (!s.System && Moved(s, now)) continue;
                s.Began = now;
                report(new(now, s.System ? Kind.SystemSound : Kind.Sound, s.System ? null : processes.Find(s.Pid), $"started, level {peak:0.000}, session of {s.Pid}"));
            }
            else if (s.Loud && now - s.LastLoud > Quiet) s.Loud = false;
        }
    }

    static readonly TimeSpan Moving = TimeSpan.FromSeconds(4);

    /// <summary>The same sound goes on through another device, because the headset was pulled out or put in. That is no new sound.</summary>
    bool Moved(Session s, DateTime now) =>
        _cut.Remove(s.Pid, out var cut) && now - cut < Moving
        || _sessions.Values.Any(o => o != s && o.Pid == s.Pid && o.Device != s.Device && now - o.LastLoud < TimeSpan.FromSeconds(1));

    [ComVisible(true)]
    sealed class Devices : IMMNotificationClient
    {
        public Action? Changed;
        public int OnDeviceStateChanged(string id, int state) { Changed?.Invoke(); return 0; }
        public int OnDeviceAdded(string id) { Changed?.Invoke(); return 0; }
        public int OnDeviceRemoved(string id) { Changed?.Invoke(); return 0; }
        public int OnDefaultDeviceChanged(int flow, int role, string? id) { Changed?.Invoke(); return 0; }
        public int OnPropertyValueChanged(string id, PropertyKey key) => 0;
    }

    [ComVisible(true)]
    sealed class Starts(Action started) : IAudioSessionEvents
    {
        public int OnDisplayNameChanged(nint name, nint ctx) => 0;
        public int OnIconPathChanged(nint path, nint ctx) => 0;
        public int OnSimpleVolumeChanged(float volume, int mute, nint ctx) => 0;
        public int OnChannelVolumeChanged(uint count, nint volumes, uint changed, nint ctx) => 0;
        public int OnGroupingParamChanged(nint group, nint ctx) => 0;
        public int OnStateChanged(int state) { if (state == 1) started(); return 0; }
        public int OnSessionDisconnected(int reason) => 0;
    }

    [ComVisible(true)]
    sealed class Listener(Action<object> began) : IAudioSessionNotification
    {
        public int OnSessionCreated(object session) { began(session); return 0; }
    }
}

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator;

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    void EnumAudioEndpoints(int flow, int state, out IMMDeviceCollection devices);
    void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    void RegisterEndpointNotificationCallback(IMMNotificationClient client);
}

struct PropertyKey { public Guid Set; public int Id; }

[ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMNotificationClient
{
    [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
    [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
    [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection { void GetCount(out int n); void Item(int i, out IMMDevice device); }

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice
{
    void Activate(ref Guid iid, int context, nint args, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    void OpenPropertyStore(int access, out nint store);
    void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionManager2
{
    void GetAudioSessionControl(nint id, int flags, out nint control);
    void GetSimpleAudioVolume(nint id, int flags, out nint volume);
    void GetSessionEnumerator(out IAudioSessionEnumerator list);
    void RegisterSessionNotification(IAudioSessionNotification n);
}

[ComImport, Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionNotification { [PreserveSig] int OnSessionCreated([MarshalAs(UnmanagedType.IUnknown)] object session); }

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionEnumerator { void GetCount(out int n); void GetSession(int i, [MarshalAs(UnmanagedType.IUnknown)] out object control); }

[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionControl2
{
    void GetState(out int state);
    void GetDisplayName(out nint s);
    void SetDisplayName(nint s, nint ctx);
    void GetIconPath(out nint s);
    void SetIconPath(nint s, nint ctx);
    void GetGroupingParam(out Guid g);
    void SetGroupingParam(ref Guid g, nint ctx);
    void RegisterAudioSessionNotification(IAudioSessionEvents n);
    void UnregisterAudioSessionNotification(nint n);
    void GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string s);
    void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string s);
    [PreserveSig] int GetProcessId(out int pid);
    [PreserveSig] int IsSystemSoundsSession();
}

[ComImport, Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionEvents
{
    [PreserveSig] int OnDisplayNameChanged(nint name, nint ctx);
    [PreserveSig] int OnIconPathChanged(nint path, nint ctx);
    [PreserveSig] int OnSimpleVolumeChanged(float volume, int mute, nint ctx);
    [PreserveSig] int OnChannelVolumeChanged(uint count, nint volumes, uint changed, nint ctx);
    [PreserveSig] int OnGroupingParamChanged(nint group, nint ctx);
    [PreserveSig] int OnStateChanged(int state);
    [PreserveSig] int OnSessionDisconnected(int reason);
}

[ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioMeterInformation { [PreserveSig] int GetPeakValue(out float peak); }

/// <summary>Every audio session has this one as well as its meter.</summary>
[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISimpleAudioVolume
{
    [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
    [PreserveSig] int GetMasterVolume(out float level);
    [PreserveSig] int SetMute(int mute, ref Guid ctx);
    [PreserveSig] int GetMute(out int mute);
}
