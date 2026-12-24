using System.Runtime.InteropServices;
using WhoDidThat.Core;

/// <summary>Two sound devices that are not there: a headset that can be pulled out and a loudspeaker.</summary>
static class FakeSound
{
    /// <summary>The program of this test plays on the headset, which is pulled out, and goes on through the loudspeaker.</summary>
    public static bool Try()
    {
        var table = new ProcessTable();
        table.Refresh();
        var seen = new List<Happening>();
        var headset = new Device("headset");
        var speaker = new Device("speaker") { Tune = { Peak = 0 } };
        var pc = new Enumerator { All = [headset, speaker] };
        var options = new Options();
        var blocks = new Blocks(options, () => { });
        var watch = new SoundWatch(table, h => { lock (seen) seen.Add(h); }, blocks) { Open = () => pc };
        using var stop = new CancellationTokenSource();
        var run = new Thread(() => watch.Run(stop.Token));
        run.Start();
        int Told() { lock (seen) return seen.Count; }
        Thread.Sleep(400);
        bool first = Told() == 1;
        // Pulled out: everything about it fails from now on, and the sound goes on elsewhere after a moment.
        headset.Gone = true;
        headset.Tune.Gone = true;
        pc.All = [speaker];
        pc.Client?.OnDeviceStateChanged("headset", 4);
        Thread.Sleep(700);
        speaker.Tune.Peak = 0.2f;
        Thread.Sleep(400);
        bool moved = Told() == 1 && watch.Error == null;
        // Put in again, with a program that is blocked: silent there at once, not at the next look.
        blocks.Set(new() { Kind = BlockKind.Sound, Name = "Probe", Target = Environment.ProcessPath! }, true);
        Thread.Sleep(200);
        bool silent = speaker.Tune.Muted == 1;
        var again = new Device("headset 2");
        pc.All = [again, speaker];
        pc.Client?.OnDeviceAdded("headset 2");
        Thread.Sleep(200);
        bool soon = again.Tune.Muted == 1;
        // A quiet while later the same program begins anew. That is told.
        blocks.Set(options.Blocked[0], false);
        speaker.Tune.Peak = again.Tune.Peak = 0;
        Thread.Sleep(1700);
        speaker.Tune.Peak = 0.2f;
        Thread.Sleep(300);
        bool anew = Told() == 2 && speaker.Tune.Muted == 0 && again.Tune.Muted == 0;
        // One sound ends and another begins on the same device: that is a new one, however soon.
        speaker.Tune.Peak = 0;
        speaker.Tune = new("speaker, next") { Peak = 0.2f };
        watch.LookAgain();
        Thread.Sleep(400);
        bool next = Told() == 3;
        stop.Cancel();
        bool ended = run.Join(3000);
        if (!(first && moved && silent && soon && anew && next && ended)) Console.WriteLine($"   told {first}, moved {moved}, silent {silent}, at once {soon}, anew {anew}, next {next} ({Told()}), ended {ended}, {watch.Error}");
        return first && moved && silent && soon && anew && next && ended;
    }

    sealed class Enumerator : IMMDeviceEnumerator, IMMDeviceCollection
    {
        public volatile Device[] All = [];
        public IMMNotificationClient? Client;
        public void EnumAudioEndpoints(int flow, int state, out IMMDeviceCollection devices) => devices = new Enumerator { All = All };
        public void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device) => device = All[0];
        public void GetDevice(string id, out IMMDevice device) => device = All[0];
        public void RegisterEndpointNotificationCallback(IMMNotificationClient client) => Client = client;
        public void GetCount(out int n) => n = All.Length;
        public void Item(int i, out IMMDevice device) => device = All[i];
    }

    sealed class Device(string id) : IMMDevice, IAudioSessionManager2, IAudioSessionEnumerator
    {
        public volatile bool Gone;
        public Tune Tune { get; set; } = new(id);
        void Check() { if (Gone) throw new COMException("The device is gone."); }
        public void Activate(ref Guid iid, int context, nint args, out object o) { Check(); o = this; }
        public void OpenPropertyStore(int access, out nint store) => store = 0;
        public void GetId(out string name) { Check(); name = id; }
        public void GetAudioSessionControl(nint i, int flags, out nint control) => control = 0;
        public void GetSimpleAudioVolume(nint i, int flags, out nint volume) => volume = 0;
        public void GetSessionEnumerator(out IAudioSessionEnumerator list) { Check(); list = this; }
        public void RegisterSessionNotification(IAudioSessionNotification n) { }
        public void GetCount(out int n) => n = 1;
        public void GetSession(int i, out object control) => control = Tune;
    }

    sealed class Tune(string id) : IAudioSessionControl2, IAudioMeterInformation, ISimpleAudioVolume
    {
        public volatile float Peak = 0.2f;
        public volatile int Muted;
        public volatile bool Gone;
        const int Lost = unchecked((int)0x88890004);
        public int GetPeakValue(out float peak) { peak = Peak; return Gone ? Lost : 0; }
        public int GetMute(out int mute) { mute = Muted; return Gone ? Lost : 0; }
        public int SetMute(int mute, ref Guid ctx) { Muted = mute; return Gone ? Lost : 0; }
        public int SetMasterVolume(float level, ref Guid ctx) => 0;
        public int GetMasterVolume(out float level) { level = 1; return 0; }
        public int GetProcessId(out int pid) { pid = Environment.ProcessId; return 0; }
        public int IsSystemSoundsSession() => 1;
        public void GetSessionInstanceIdentifier(out string s) => s = "tune of " + id;
        public void GetSessionIdentifier(out string s) => s = id;
        public void GetState(out int state) => state = 1;
        public void GetDisplayName(out nint s) => s = 0;
        public void SetDisplayName(nint s, nint ctx) { }
        public void GetIconPath(out nint s) => s = 0;
        public void SetIconPath(nint s, nint ctx) { }
        public void GetGroupingParam(out Guid g) => g = default;
        public void SetGroupingParam(ref Guid g, nint ctx) { }
        public void RegisterAudioSessionNotification(IAudioSessionEvents n) { }
        public void UnregisterAudioSessionNotification(nint n) { }
    }
}
