// "Crazy" features: walk-away lock, smart auto-ANC from room noise,
// earbuds-as-PC-remote, and the find-my-buds radar.

using NothingBuds.Bluetooth;
using System.IO;
using System.Runtime.InteropServices;

namespace NothingBuds.Services;

/// <summary>Locks the PC when the buds drop off and stay gone, e.g. you walked
/// away wearing them. Not when they were put in the case (both charging), and
/// not when Windows still has their audio (only our control link dropped).</summary>
public sealed class WalkAwayLock
{
    private readonly DeviceManager _devices;

    public WalkAwayLock(DeviceManager devices)
    {
        _devices = devices;
        _devices.LinkLost += OnLost;
    }

    private async void OnLost(EarDevice dev)
    {
        if (!AppSettings.Current.WalkAwayLock) return;
        if (dev.ChargingLeft && dev.ChargingRight)
        {
            Log.Info("Walk-away: buds went into the case, not locking");
            return;
        }
        // Gone at BOTH checks (15 s and 30 s), with no reconnect in between, so a
        // brief drop or a firmware hiccup never locks the PC.
        var lostAt = DateTime.UtcNow;
        for (int check = 0; check < 2; check++)
        {
            await Task.Delay(TimeSpan.FromSeconds(15));
            if (!AppSettings.Current.WalkAwayLock || !_devices.IsRemembered(dev.Mac)) return;
            if (_devices.ConnectedDevices.Any(d => d.Mac == dev.Mac && d.Connected)) return;
            if (_devices.LastConnectedAt(dev.Mac) > lostAt) return; // came back meanwhile
            if (AudioAutoSwitch.BudsAudioActive(dev.Name)) return;  // still in range
        }
        Log.Info($"Walk-away: {dev.Name} gone for 30 s, locking PC");
        LockWorkStation();
    }

    [DllImport("user32.dll")] private static extern bool LockWorkStation();
}

/// <summary>Measures room noise with the laptop's own mic and flips the buds
/// between ANC (loud) and Transparency (quiet). Audio is analysed in memory
/// only: never recorded, stored or sent anywhere.</summary>
public sealed class SmartAnc : IDisposable
{
    private readonly DeviceManager _devices;
    private Thread? _thread;
    private volatile bool _run;

    /// <summary>Room noise floor in dBFS, and the state it maps to ("loud"/"quiet").</summary>
    public event Action<double, string>? Level;
    public event Action<string>? Status;
    public string MicName { get; private set; } = "";

    public SmartAnc(DeviceManager devices) => _devices = devices;

    public void SetEnabled(bool on)
    {
        if (on && !_run)
        {
            _run = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = "smart-anc" };
            _thread.Start();
        }
        else if (!on && _run)
        {
            _run = false;
            _thread?.Join(1500);
            Status?.Invoke("Off");
        }
    }

    private void Loop()
    {
        uint dev = PickMic(out string name);
        if (dev == uint.MaxValue)
        {
            Status?.Invoke("No built-in microphone found (the buds' own mic is skipped on purpose).");
            _run = false;
            return;
        }
        MicName = name;
        var fmt = new WaveFormat { wFormatTag = 1, nChannels = 1, nSamplesPerSec = 16000,
                                   nAvgBytesPerSec = 32000, nBlockAlign = 2, wBitsPerSample = 16 };
        int rc = waveInOpen(out IntPtr h, dev, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
        if (rc != 0)
        {
            Status?.Invoke($"Can't open the microphone (error {rc}). Check Windows privacy settings → Microphone.");
            _run = false;
            return;
        }
        const int BufBytes = 3200, Bufs = 4, HdrSize = 48; // 100 ms each
        var hdrs = new IntPtr[Bufs];
        var datas = new IntPtr[Bufs];
        var levels = new Queue<double>(); // last 5 s of 100 ms levels
        string state = "", pending = ""; DateTime pendingSince = DateTime.MinValue, lastSwitch = DateTime.MinValue;
        try
        {
            for (int i = 0; i < Bufs; i++)
            {
                datas[i] = Marshal.AllocHGlobal(BufBytes);
                hdrs[i] = Marshal.AllocHGlobal(HdrSize);
                for (int b = 0; b < HdrSize; b++) Marshal.WriteByte(hdrs[i], b, 0);
                Marshal.WriteIntPtr(hdrs[i], 0, datas[i]);
                Marshal.WriteInt32(hdrs[i], 8, BufBytes);
                waveInPrepareHeader(h, hdrs[i], HdrSize);
                waveInAddBuffer(h, hdrs[i], HdrSize);
            }
            waveInStart(h);
            Status?.Invoke($"Listening with {name}");
            Log.Info($"Smart ANC on, mic: {name}");
            var samples = new short[BufBytes / 2];
            while (_run)
            {
                Thread.Sleep(50);
                for (int i = 0; i < Bufs; i++)
                {
                    if ((Marshal.ReadInt32(hdrs[i], 24) & 1 /* WHDR_DONE */) == 0) continue;
                    int got = Marshal.ReadInt32(hdrs[i], 12);
                    Marshal.Copy(datas[i], samples, 0, got / 2);
                    double sum = 0;
                    for (int s = 0; s < got / 2; s++) sum += (double)samples[s] * samples[s];
                    double rms = Math.Sqrt(sum / Math.Max(1, got / 2));
                    levels.Enqueue(20 * Math.Log10(Math.Max(rms, 1) / 32768.0));
                    if (levels.Count > 50) levels.Dequeue();
                    waveInAddBuffer(h, hdrs[i], HdrSize);
                }
                if (levels.Count < 20) continue;
                // 30th percentile = steady background noise; talking or a door bang won't trip it.
                var sorted = levels.OrderBy(v => v).ToList();
                double floor = sorted[(int)(sorted.Count * 0.3)];
                double thr = AppSettings.Current.SmartAncThreshold;
                string now = floor > thr ? "loud" : floor < thr - 8 ? "quiet" : state;
                Level?.Invoke(floor, now == "" ? "…" : now);
                if (now == "" || now == state) { pending = ""; continue; }
                if (now != pending) { pending = now; pendingSince = DateTime.UtcNow; continue; }
                // Must hold 6 s, and at most one switch per 20 s, so it never flaps.
                if (DateTime.UtcNow - pendingSince < TimeSpan.FromSeconds(6)) continue;
                if (DateTime.UtcNow - lastSwitch < TimeSpan.FromSeconds(20)) continue;
                state = now; pending = ""; lastSwitch = DateTime.UtcNow;
                var d = _devices.ActiveDevice;
                if (d == null || !d.Connected || !d.Profile.HasAnc) continue;
                var target = state == "loud" ? AncMode.High : AncMode.Transparency;
                if (d.Anc == target) continue;
                Log.Info($"Smart ANC: room {floor:F0} dB ({state}) -> {target}");
                _ = d.SetAncAsync(target);
            }
        }
        finally
        {
            waveInStop(h);
            waveInReset(h);
            for (int i = 0; i < Bufs; i++)
            {
                if (hdrs[i] != IntPtr.Zero) { waveInUnprepareHeader(h, hdrs[i], HdrSize); Marshal.FreeHGlobal(hdrs[i]); }
                if (datas[i] != IntPtr.Zero) Marshal.FreeHGlobal(datas[i]);
            }
            waveInClose(h);
            Log.Info("Smart ANC off");
        }
    }

    /// <summary>The PC's own mic. Never a Bluetooth headset mic: opening that
    /// would drop the buds into low-quality call mode.</summary>
    private static uint PickMic(out string name)
    {
        name = "";
        uint best = uint.MaxValue; int bestScore = -1;
        uint n = waveInGetNumDevs();
        for (uint i = 0; i < n; i++)
        {
            var caps = new WaveInCaps();
            if (waveInGetDevCapsW(i, ref caps, (uint)Marshal.SizeOf<WaveInCaps>()) != 0) continue;
            string p = caps.szPname ?? "";
            if (p.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase) ||
                p.Contains("Headset", StringComparison.OrdinalIgnoreCase) ||
                p.Contains("Buds", StringComparison.OrdinalIgnoreCase) ||
                p.Contains("Nothing", StringComparison.OrdinalIgnoreCase)) continue;
            int score = p.Contains("Array", StringComparison.OrdinalIgnoreCase) ? 2
                      : p.Contains("Microphone", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            if (score > bestScore) { best = i; bestScore = score; name = p; }
        }
        return best;
    }

    public void Dispose() => SetEnabled(false);

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort wFormatTag, nChannels; public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WaveInCaps
    {
        public ushort wMid, wPid; public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint dwFormats; public ushort wChannels, wReserved1;
    }
    [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern int waveInGetDevCapsW(uint id, ref WaveInCaps caps, uint size);
    [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr h, uint id, ref WaveFormat fmt, IntPtr cb, IntPtr inst, uint flags);
    [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr h);
    [DllImport("winmm.dll")] private static extern int waveInStop(IntPtr h);
    [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr h);
    [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr h);
}

/// <summary>Turns your taps into PC actions. Windows sends the buds' tap
/// signals (next / previous / play-pause) to whichever app owns the media
/// controls, not as key presses. So while remote mode is on we become that app
/// by playing silence, catch the button presses, and pass anything left on
/// "Normal" on to your real music app.</summary>
public sealed class MediaRemote : IDisposable
{
    public static readonly (string Key, string Label)[] Actions =
    {
        ("Normal", "Normal (music)"),
        ("MicMute", "Mute / unmute mic"),
        ("NextSlide", "Next slide (→)"),
        ("PrevSlide", "Previous slide (←)"),
        ("Screenshot", "Screenshot (Win+Shift+S)"),
        ("ShowDesktop", "Show desktop (Win+D)"),
        ("Lock", "Lock PC"),
    };
    // Keys stay the old VK numbers so saved settings keep working.
    public static readonly (int Vk, string Label, byte GestureCode)[] Signals =
    {
        (0xB0, "Next track", 0x09),
        (0xB1, "Previous track", 0x08),
        (0xB3, "Play / pause", 0x02),
    };

    private Windows.Media.Playback.MediaPlayer? _player;
    private Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager? _sessions;
    private string? _lastMusicApp;

    /// <summary>Feedback for the tray (e.g. "Mic muted").</summary>
    public event Action<string>? Feedback;
    public bool Enabled => _player != null;

    public async void SetEnabled(bool on)
    {
        try
        {
            if (on && _player == null) await StartAsync();
            else if (!on && _player != null) Stop();
        }
        catch (Exception ex) { Log.Info($"PC remote failed: {ex.Message}"); Stop(); }
    }

    private async Task StartAsync()
    {
        _sessions ??= await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        // Remember who was playing so "Normal" taps can be forwarded there.
        _lastMusicApp = _sessions.GetCurrentSession()?.SourceAppUserModelId;

        var p = new Windows.Media.Playback.MediaPlayer { IsLoopingEnabled = true, Volume = 0 };
        p.CommandManager.IsEnabled = false; // we handle the buttons ourselves
        var smtc = p.SystemMediaTransportControls;
        smtc.IsEnabled = smtc.IsPlayEnabled = smtc.IsPauseEnabled = smtc.IsNextEnabled = smtc.IsPreviousEnabled = true;
        smtc.DisplayUpdater.Type = Windows.Media.MediaPlaybackType.Music;
        smtc.DisplayUpdater.MusicProperties.Title = "NothingBuds remote";
        smtc.DisplayUpdater.MusicProperties.Artist = "Taps control your PC";
        smtc.DisplayUpdater.Update();
        smtc.ButtonPressed += (_, e) =>
        {
            int vk = e.Button switch
            {
                Windows.Media.SystemMediaTransportControlsButton.Next => 0xB0,
                Windows.Media.SystemMediaTransportControlsButton.Previous => 0xB1,
                Windows.Media.SystemMediaTransportControlsButton.Play or
                Windows.Media.SystemMediaTransportControlsButton.Pause => 0xB3,
                _ => 0,
            };
            if (vk == 0) return;
            string action = AppSettings.Current.RemoteMap.TryGetValue(vk.ToString(), out var a) ? a : "Normal";
            Log.Info($"PC remote: {e.Button} -> {action}");
            System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() => Run(action, vk)));
        };
        p.Source = Windows.Media.Core.MediaSource.CreateFromStream(await SilenceAsync(), "audio/wav");
        p.Play();
        smtc.PlaybackStatus = Windows.Media.MediaPlaybackStatus.Playing;
        _player = p;
        Log.Info($"PC remote on (music app: {_lastMusicApp ?? "none"})");
    }

    private void Stop()
    {
        if (_player == null) return;
        try { _player.Pause(); _player.Dispose(); } catch { }
        _player = null;
        Log.Info("PC remote off");
    }

    private void Run(string action, int vk)
    {
        switch (action)
        {
            case "MicMute":
                var m = AudioDevices.ToggleMicMute();
                if (m != null) Feedback?.Invoke(m.Value ? "Mic muted" : "Mic on");
                break;
            case "NextSlide": Keys(0x27); break;                // →
            case "PrevSlide": Keys(0x25); break;                // ←
            case "Screenshot": Keys(0x5B, 0x10, 0x53); break;   // Win+Shift+S
            case "ShowDesktop": Keys(0x5B, 0x44); break;        // Win+D
            case "Lock": LockWorkStation(); break;
            default: _ = ForwardToMusicAsync(vk); break;
        }
    }

    /// <summary>"Normal" taps go to the real music app (Spotify, browser…), not to our silence.</summary>
    private async Task ForwardToMusicAsync(int vk)
    {
        if (_sessions == null) return;
        var all = _sessions.GetSessions();
        var target = all.FirstOrDefault(s => s.SourceAppUserModelId == _lastMusicApp)
                  ?? all.FirstOrDefault(s => !s.SourceAppUserModelId.Contains("NothingBuds", StringComparison.OrdinalIgnoreCase));
        if (target == null) return;
        _lastMusicApp = target.SourceAppUserModelId;
        _ = vk switch
        {
            0xB0 => await target.TrySkipNextAsync(),
            0xB1 => await target.TrySkipPreviousAsync(),
            _ => await target.TryTogglePlayPauseAsync(),
        };
    }

    /// <summary>One second of 8 kHz silence as an in-memory WAV, looped.</summary>
    private static async Task<Windows.Storage.Streams.InMemoryRandomAccessStream> SilenceAsync()
    {
        const int rate = 8000, bytes = rate * 2;
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes); w.Write(new byte[bytes]);
        var s = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var dw = new Windows.Storage.Streams.DataWriter(s.GetOutputStreamAt(0)))
        {
            dw.WriteBytes(ms.ToArray());
            await dw.StoreAsync();
            await dw.FlushAsync();
            dw.DetachStream();
        }
        s.Seek(0);
        return s;
    }

    /// <summary>Press keys in order, release in reverse (a chord).</summary>
    private static void Keys(params ushort[] vks)
    {
        var inputs = new List<Input>();
        foreach (var vk in vks) inputs.Add(Key(vk, false));
        foreach (var vk in vks.Reverse()) inputs.Add(Key(vk, true));
        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Input>());
    }
    private static Input Key(ushort vk, bool up) => new()
    {
        type = 1,
        ki = new KeybdInput { wVk = vk, dwFlags = up ? 2u : 0u },
    };

    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential)]
    private struct KeybdInput { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KeybdInput ki; }
    [DllImport("user32.dll")] private static extern uint SendInput(uint n, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
}

/// <summary>Hot/cold finder: the buds broadcast Bluetooth LE packets
/// (maker 0x0CCB = Nothing) that carry their classic address reversed, so we
/// can pick out *your* pair and track its signal strength.</summary>
public sealed class BudsRadar : IDisposable
{
    private Windows.Devices.Bluetooth.Advertisement.BluetoothLEAdvertisementWatcher? _w;
    private byte[] _macRev = [];
    private double? _smooth;
    public DateTime LastSeen { get; private set; } = DateTime.MinValue;

    /// <summary>Smoothed signal strength in dBm (higher = closer).</summary>
    public event Action<double>? Signal;

    public bool Running => _w != null;

    public void Start(string mac)
    {
        Stop();
        _macRev = BluetoothEndPoint.ParseMac(mac).Reverse().ToArray();
        _smooth = null;
        _w = new() { ScanningMode = Windows.Devices.Bluetooth.Advertisement.BluetoothLEScanningMode.Active };
        _w.Received += (_, a) =>
        {
            foreach (var m in a.Advertisement.ManufacturerData)
            {
                if (m.CompanyId != 0x0CCB) continue;
                var data = new byte[m.Data.Length];
                using (var r = Windows.Storage.Streams.DataReader.FromBuffer(m.Data)) r.ReadBytes(data);
                if (!Contains(data, _macRev)) continue;
                double rssi = a.RawSignalStrengthInDBm;
                _smooth = _smooth == null ? rssi : _smooth * 0.6 + rssi * 0.4;
                LastSeen = DateTime.UtcNow;
                Signal?.Invoke(_smooth.Value);
            }
        };
        _w.Start();
        Log.Info("Radar started");
    }

    public void Stop()
    {
        if (_w == null) return;
        try { _w.Stop(); } catch { }
        _w = null;
        Log.Info("Radar stopped");
    }

    private static bool Contains(byte[] hay, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= hay.Length; i++)
            if (hay.AsSpan(i, needle.Length).SequenceEqual(needle)) return true;
        return false;
    }

    public static string Describe(double dbm) => dbm switch
    {
        >= -50 => "Right here",
        >= -62 => "Very close",
        >= -72 => "Close",
        >= -82 => "Getting warm",
        _ => "Far away",
    };

    public void Dispose() => Stop();
}
