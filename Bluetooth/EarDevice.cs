// High-level earbuds device: owns an RfcommClient, runs the init sequence,
// parses responses into bindable state. Model-specific behavior comes from
// DeviceCatalog profiles; EQ flavor (listening vs legacy presets) is
// auto-detected at runtime (whichever of 0x4050 / 0x401F answers).

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;

namespace NothingBuds.Bluetooth;

public enum EqStyle { Legacy, Listening }

public sealed record EqOption(int Value, string Label);

public sealed class EarDevice : INotifyPropertyChanged, IDisposable
{
    private readonly RfcommClient _rf = new();
    private readonly SynchronizationContext? _ctx = SynchronizationContext.Current;

    public string Mac { get; }
    public string Name { get; set; }
    public DeviceProfile Profile { get; private set; }
    public string BaseModel => Profile.ModelId;

    private bool _connected;
    public bool Connected { get => _connected; private set => Set(ref _connected, value); }

    private int? _batteryLeft, _batteryRight, _batteryCase;
    public int? BatteryLeft { get => _batteryLeft; private set => Set(ref _batteryLeft, value); }
    public int? BatteryRight { get => _batteryRight; private set => Set(ref _batteryRight, value); }
    public int? BatteryCase { get => _batteryCase; private set => Set(ref _batteryCase, value); }
    private bool _chargingLeft, _chargingRight, _chargingCase;
    public bool ChargingLeft { get => _chargingLeft; private set => Set(ref _chargingLeft, value); }
    public bool ChargingRight { get => _chargingRight; private set => Set(ref _chargingRight, value); }
    public bool ChargingCase { get => _chargingCase; private set => Set(ref _chargingCase, value); }

    private string _firmware = "";
    public string Firmware { get => _firmware; private set => Set(ref _firmware, value); }

    private AncMode _anc = AncMode.High;
    public AncMode Anc { get => _anc; private set { if (Set(ref _anc, value)) OnPropertyChanged(nameof(AncLabel)); } }
    public string AncLabel => _anc.ToString();

    // EQ: two wire flavors, auto-detected.
    private EqStyle _eqStyle = EqStyle.Listening;
    public EqStyle ActiveEq
    {
        get => _eqStyle;
        private set
        {
            if (Set(ref _eqStyle, value))
            {
                OnPropertyChanged(nameof(EqOptions));
                OnPropertyChanged(nameof(EqValue));
            }
        }
    }

    private ListeningPreset _listening = ListeningPreset.Dirac;
    public ListeningPreset Listening
    {
        get => _listening;
        private set { if (Set(ref _listening, value)) { OnPropertyChanged(nameof(ListeningLabel)); OnPropertyChanged(nameof(EqValue)); } }
    }
    public string ListeningLabel => ListeningLabels.Label(_listening);

    private int _legacyEq;
    public int LegacyEq
    {
        get => _legacyEq;
        private set { if (Set(ref _legacyEq, value)) OnPropertyChanged(nameof(EqValue)); }
    }

    private static readonly EqOption[] ListeningOptions =
    {
        // Order is the grid layout: header Dirac, rows Rock/Vocals/Pop +
        // Electronic/Classical/Custom.
        new(0, "Dirac OPTEO"), new(1, "Rock"), new(4, "Vocals"),
        new(3, "Pop"), new(2, "Electronic"), new(5, "Classical"), new(6, "Custom"),
    };
    private static readonly EqOption[] LegacyOptions =
    {
        new(0, "Balanced"), new(1, "Voice"), new(2, "Treble"),
        new(3, "Bass"), new(5, "Custom"),
    };

    public IReadOnlyList<EqOption> EqOptions =>
        CustomSupported
            ? (ActiveEq == EqStyle.Listening ? ListeningOptions : LegacyOptions)
            : (ActiveEq == EqStyle.Listening
                ? ListeningOptions.Where(o => o.Value != 6).ToList()
                : LegacyOptions.Where(o => o.Value != 5).ToList());

    public int EqValue => ActiveEq == EqStyle.Listening ? (int)Listening : LegacyEq;

    public int CustomValue => ActiveEq == EqStyle.Listening ? 6 : 5;
    public bool IsCustomMode => EqValue == CustomValue;
    public bool CustomSupported => BaseModel != "B181";

    private int _cbass, _cmid, _ctreble;
    public int CustomBass { get => _cbass; private set => Set(ref _cbass, value); }
    public int CustomMid { get => _cmid; private set => Set(ref _cmid, value); }
    public int CustomTreble { get => _ctreble; private set => Set(ref _ctreble, value); }

    private bool _bassEnabled;
    public bool BassEnabled { get => _bassEnabled; private set => Set(ref _bassEnabled, value); }
    private int _bassLevel = 3;
    public int BassLevel { get => _bassLevel; private set => Set(ref _bassLevel, value); }

    private bool _inEar = true;
    public bool InEar { get => _inEar; private set => Set(ref _inEar, value); }
    private bool _latency;
    public bool Latency { get => _latency; private set => Set(ref _latency, value); }
    private bool _personalAnc;
    public bool PersonalAnc { get => _personalAnc; private set => Set(ref _personalAnc, value); }

    private string _status = "Disconnected";
    public string Status { get => _status; private set => Set(ref _status, value); }

    private string _gestureSummary = "";
    public string GestureSummary { get => _gestureSummary; private set => Set(ref _gestureSummary, value); }

    // ----- dual connection (shown only when the buds answer 0xC027) -----
    public sealed record DualDevice(string Mac, string Name, bool Connected, bool IsSelf);
    private bool? _dualEnabled;
    public bool? DualEnabled { get => _dualEnabled; private set => Set(ref _dualEnabled, value); }
    private List<DualDevice> _dualDevices = new();
    public IReadOnlyList<DualDevice> DualDevices => _dualDevices;
    private int _dualPages;
    private int _dualTotal = -1;
    private DateTime _dualListAt = DateTime.MinValue;

    public void ReadDual() { Fire(Cmd.DualRead); }

    public async Task SetDualAsync(bool on)
    {
        DualEnabled = on;
        Fire(Cmd.SetDual, new byte[] { (byte)(on ? 1 : 0) });
        await Task.Delay(400);
        ReadDual();
    }

    public async Task DualConnectAsync(string mac, bool connect)
    {
        var payload = new byte[7];
        payload[0] = (byte)(connect ? 1 : 0);
        BluetoothEndPoint.ParseMac(mac.Replace('-', ':')).CopyTo(payload, 1);
        Fire(Cmd.DualConnect, payload);
        await Task.Delay(1500);
        RequestDualList(reset: true, force: true);
    }

    /// <summary>Pages through the buds' device list. Never asks past the end: on the
    /// CMF Buds 2a (fw 1.0.1.60) a 0xC028 start index beyond the list makes the
    /// firmware hang and drop the whole Bluetooth link a few seconds later.</summary>
    private void RequestDualList(bool reset, bool force = false)
    {
        if (reset)
        {
            // A burst of connection events must not turn into a burst of list requests.
            if (!force && DateTime.UtcNow - _dualListAt < TimeSpan.FromSeconds(3)) return;
            _dualListAt = DateTime.UtcNow;
            _dualDevices = new(); _dualPages = 0; _dualTotal = -1;
        }
        else if (_dualTotal < 0 || _dualDevices.Count >= _dualTotal) return;
        if (_dualPages++ >= 4) return;
        Fire(Cmd.DualList, new byte[] { (byte)(_dualDevices.Count & 0xFF) });
    }

    private void ParseDualList(byte[] p)
    {
        // Layout: [total devices, start index, devices in this page, entries...]
        if (p.Length < 3) return;
        _dualTotal = p[0];
        int count = p[2], off = 3, added = 0;
        var list = new List<DualDevice>(_dualDevices);
        for (int i = 0; i < count && off + 8 <= p.Length; i++)
        {
            byte flags = p[off];
            string mac = string.Join(":", p.Skip(off + 1).Take(6).Select(b => b.ToString("X2")));
            int nameLen = p[off + 7] & 0x7F;
            string name = off + 8 + nameLen <= p.Length
                ? Encoding.UTF8.GetString(p, off + 8, nameLen).Trim('\0') : "";
            off += 8 + nameLen;
            if (list.Any(x => x.Mac == mac)) continue;
            list.Add(new DualDevice(mac, string.IsNullOrWhiteSpace(name) ? mac : name,
                                    (flags & 0x0F) != 0, (flags & 0xF0) != 0));
            added++;
        }
        _dualDevices = list;
        OnPropertyChanged(nameof(DualDevices));
        // Next page only while the buds still have devices we haven't seen.
        if (added > 0 && _dualDevices.Count < _dualTotal) RequestDualList(reset: false);
    }

    /// <summary>Asks for the battery and waits for any reply frame.</summary>
    private bool AnswersWithin(int ms)
    {
        using var got = new ManualResetEventSlim(false);
        void H(ushort c, byte[] p) => got.Set();
        _rf.FrameReceived += H;
        try
        {
            _rf.Send(Cmd.Battery);
            return got.Wait(ms);
        }
        catch { return false; }
        finally { _rf.FrameReceived -= H; }
    }

    // ----- ear detection -----
    private bool? _bothWorn;
    /// <summary>True with both buds in the ears, false when either is out, null until the buds say.</summary>
    public bool? BothWorn { get => _bothWorn; private set => Set(ref _bothWorn, value); }

    private void ParseWear(byte[] p)
    {
        if (p.Length < 3 || !Profile.HasInEar) return;
        bool anyOut = false, anyReported = false;
        for (int i = 0; i < p[0] && 2 + i * 2 < p.Length; i++)
        {
            byte side = p[1 + i * 2], st = p[2 + i * 2];
            if (side is not (2 or 3)) continue;       // 0 = padding / case
            anyReported = true;
            if ((st & 0x08) == 0) anyOut = true; // bit 3 = this bud is in an ear
        }
        if (!anyReported) return;
        Services.Log.Info($"Wear: {(anyOut ? "a bud is out" : "both buds in")} ({Convert.ToHexString(p)})");
        BothWorn = !anyOut;
    }

    /// <summary>Touch controls as reported by the buds: (side, gesture) -> action code.</summary>
    private Dictionary<(byte side, byte control, byte gesture), byte> _gestures = new();
    public IReadOnlyDictionary<(byte side, byte control, byte gesture), byte> GestureMap => _gestures;
    public GestureFamily? GestureFamily => Gestures.For(BaseModel);
    public bool GesturesSupported => GestureFamily != null && _gestures.Count > 0;

    // Hero images + colorways.
    private string _color = "";
    public string SelectedColor
    {
        get => _color;
        set
        {
            if (Set(ref _color, value))
            {
                OnPropertyChanged(nameof(ImageLeft));
                OnPropertyChanged(nameof(ImageRight));
                OnPropertyChanged(nameof(ImageSingle));
            }
        }
    }

    public bool HasImages => Profile.ImagePrefix != null;
    public string? ImageLeft => Img("left");
    public string? ImageRight => Img("right");
    public string? ImageSingle => Profile.SingleImage ? Img(null) : null;

    private string? Img(string? side)
    {
        var p = Profile;
        if (p.ImagePrefix == null) return null;
        string tok = p.ImageToken(SelectedColor);
        string file = p.Colors.Length == 0
            ? (side == null ? $"{p.ImagePrefix}.png" : $"{p.ImagePrefix}_{side}.png")
            : (side == null
                ? $"{p.ImagePrefix}_{tok}.png"
                : $"{p.ImagePrefix}_{tok}_{side}.png");
        return $"Assets/Buds/{file}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Raised when the RFCOMM link drops (buds left, taken by phone, case closed).</summary>
    public event Action<EarDevice>? ConnectionLost;

    public EarDevice(string mac, string name)
    {
        Mac = BluetoothEndPoint.Normalize(mac);
        Name = name;
        Profile = DeviceCatalog.Resolve(name);
        _eqStyle = Profile.Eq == EqHint.Legacy ? EqStyle.Legacy : EqStyle.Listening;
        _color = Profile.Colors.Length > 0 ? Profile.Colors[0] : "";
        _rf.FrameReceived += OnFrame;
        _rf.Disconnected += () =>
        {
            bool was = Connected;
            Connected = false;
            Status = "Reconnecting…";
            if (was)
            {
                Services.Log.Info($"Link lost {Mac}");
                ConnectionLost?.Invoke(this);
            }
        };
    }

    /// <summary>Re-resolve profile (friendly name may have changed); returns true if model changed.</summary>
    public bool RefreshProfile(string friendlyName)
    {
        var p = DeviceCatalog.Resolve(friendlyName);
        return ApplyProfile(p);
    }

    /// <summary>Pin profile to a remembered model id (survives user-renamed buds).</summary>
    public bool ApplyModel(string modelId)
    {
        if (string.IsNullOrEmpty(modelId)) return false;
        return ApplyProfile(DeviceCatalog.ByModel(modelId));
    }

    private bool ApplyProfile(DeviceProfile p)
    {
        if (p.ModelId == Profile.ModelId) return false;
        Profile = p;
        ActiveEq = p.Eq == EqHint.Legacy ? EqStyle.Legacy : EqStyle.Listening;
        SelectedColor = p.Colors.Length > 0 ? p.Colors[0] : "";
        OnPropertyChanged(nameof(HasImages));
        OnPropertyChanged(nameof(Profile));
        OnPropertyChanged(nameof(BaseModel));
        return true;
    }

    private void SetUi(Action a)
    {
        try
        {
            var disp = System.Windows.Application.Current?.Dispatcher;
            if (disp != null && !disp.CheckAccess()) { disp.BeginInvoke(a); return; }
        }
        catch { }
        if (_ctx != null && SynchronizationContext.Current != _ctx)
        { try { _ctx.Post(_ => a(), null); return; } catch { } }
        a();
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(prop);
        return true;
    }
    private void OnPropertyChanged(string? prop) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));

    private EqStyle? _eqConfirmed;

    public async Task ConnectAsync(CancellationToken ct = default, int timeoutMs = 8000)
    {
        Status = "Connecting…";
        _eqConfirmed = null;
        await Task.Run(() =>
        {
            Exception? last = null;
            foreach (int ch in ControlChannels.For(Mac, Profile.ModelId))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    _rf.Connect(Mac, ch, timeoutMs);
                    // Some channels accept the connection but never answer (on the CMF Buds
                    // Pro 2 the service lookup can land on one). Only a reply counts.
                    if (!AnswersWithin(2000))
                    {
                        _rf.Disconnect();
                        NothingBuds.Services.Log.Info($"Channel {ch} on {Mac} connected but stayed silent, trying the next");
                        last = new System.IO.IOException($"Channel {ch} on {Mac} is silent");
                        continue;
                    }
                    ControlChannels.Remember(Mac, _rf.Channel);
                    NothingBuds.Services.Log.Info(ch < 0
                        ? $"Connected {Mac} via service lookup (RFCOMM channel {_rf.Channel})"
                        : $"Connected {Mac} on RFCOMM channel {ch}");
                    return;
                }
                catch (Exception ex) when (ex is System.IO.IOException or TimeoutException)
                {
                    NothingBuds.Services.Log.Info($"Channel {ch} on {Mac} failed: {ex.Message}");
                    last = ex;
                }
            }
            throw last ?? new System.IO.IOException($"No control channel answered on {Mac}");
        }, ct);
        Connected = true;
        Status = "Connected";
        await DetectEqStyleAsync(ct);
        await RefreshAllAsync(ct);
    }

    /// <summary>Probe EQ flavors sequentially: the first answer wins and sticks.
    /// Simultaneous reads raced on models that echo both (B172).</summary>
    private async Task DetectEqStyleAsync(CancellationToken ct)
    {
        EqStyle first = Profile.Eq == EqHint.Legacy ? EqStyle.Legacy : EqStyle.Listening;
        EqStyle second = first == EqStyle.Legacy ? EqStyle.Listening : EqStyle.Legacy;
        Fire(first == EqStyle.Legacy ? Cmd.LegacyEqRead : Cmd.ListeningRead);
        try { await Task.Delay(600, ct); } catch (TaskCanceledException) { return; }
        if (_eqConfirmed.HasValue || !Connected) return;
        Fire(second == EqStyle.Legacy ? Cmd.LegacyEqRead : Cmd.ListeningRead);
        try { await Task.Delay(500, ct); } catch (TaskCanceledException) { return; }
        if (!_eqConfirmed.HasValue && Connected)
        {
            ActiveEq = first; // silent buds: trust the profile hint, stay stable
            _eqConfirmed = first;
        }
    }

    public void Disconnect()
    {
        _rf.FrameReceived -= OnFrame;
        _rf.Disconnect();
        Connected = false;
        Status = "Disconnected";
    }

    /// <summary>Send that degrades to "reconnecting" instead of throwing on a dead link.</summary>
    private bool Fire(ushort command, byte[]? payload = null)
    {
        try
        {
            if (payload == null) _rf.Send(command);
            else _rf.Send(command, payload);
            return true;
        }
        catch (Exception ex)
        {
            if (Connected)
            {
                Connected = false;
                Status = "Reconnecting…";
                Services.Log.Info($"Send failed {Mac}: {ex.GetType().Name}; will retry");
                ConnectionLost?.Invoke(this);
            }
            return false;
        }
    }

    /// <summary>Init sequence with the confirmed EQ flavor.</summary>
    public async Task RefreshAllAsync(CancellationToken ct = default)
    {
        if (!Connected) return;
        Status = "Syncing…";
        var eqRead = ActiveEq == EqStyle.Legacy ? Cmd.LegacyEqRead : Cmd.ListeningRead;
        var steps = new List<(ushort cmd, Func<bool> gate)>
        {
            (Cmd.Battery, () => true),
            (eqRead, () => true),
            (Cmd.Firmware, () => true),
            (Cmd.InEarRead, () => Profile.HasInEar),
            (Cmd.LatencyRead, () => true),
            (Cmd.GetGesture, () => true),
            (Cmd.DualRead, () => true),
            (Cmd.AncRead, () => Profile.HasAnc),
            (Cmd.AdvancedEqRead, () => true),
            (Cmd.BassRead, () => Profile.HasBass),
            (Cmd.PersonalAncRead, () => Profile.HasPersonalAnc),
        };
        foreach (var (cmd, gate) in steps)
        {
            if (!Connected) return;
            if (gate()) Fire(cmd);
            try { await Task.Delay(110, ct); } catch (TaskCanceledException) { return; }
        }
        // Read the saved custom curve even off Custom, so the Sound page can show it.
        if (Connected && CustomSupported) Fire(Cmd.CustomEqRead);
        try { await Task.Delay(300, ct); } catch (TaskCanceledException) { }
        if (Connected) Status = "Connected";
    }

    private void OnFrame(ushort cmd, byte[] p)
    {
        SetUi(() =>
        {
            switch (cmd)
            {
                case Cmd.RespBattery:
                case Cmd.EventBattery:
                    ParseBattery(p);
                    break;
                case Cmd.RespFirmware:
                    Firmware = Encoding.ASCII.GetString(p).Trim('\0');
                    break;
                case Cmd.RespListening:
                    if (!_eqConfirmed.HasValue || _eqConfirmed == EqStyle.Listening)
                    {
                        ActiveEq = EqStyle.Listening;
                        _eqConfirmed = EqStyle.Listening;
                        if (p.Length >= 1) Listening = (ListeningPreset)p[0];
                    }
                    break;
                case Cmd.RespLegacyEq:
                    if (!_eqConfirmed.HasValue || _eqConfirmed == EqStyle.Legacy)
                    {
                        ActiveEq = EqStyle.Legacy;
                        _eqConfirmed = EqStyle.Legacy;
                        if (p.Length >= 1) LegacyEq = p[0];
                    }
                    break;
                case Cmd.RespAnc:
                case Cmd.EventAnc:
                    // The mode sits in the last [01, mode, 00] group: B172 sends just
                    // that group, B185 (Buds 2a) prefixes another one: 02 01 00 01 <mode> 00.
                    if (p.Length >= 3 && p.Length % 3 == 0) Anc = AncWire.FromWire(p[^2]);
                    else if (p.Length >= 2) Anc = AncWire.FromWire(p[1]);
                    else if (p.Length >= 1) Anc = AncWire.FromWire(p[0]);
                    break;
                case Cmd.RespBass:
                    if (p.Length >= 2) { BassEnabled = p[0] != 0; BassLevel = Math.Clamp(p[1] / 2, 1, 5); }
                    break;
                case Cmd.RespLatency:
                    if (p.Length >= 1) Latency = p[0] == 1;
                    break;
                case Cmd.RespInEar:
                    if (p.Length >= 3) InEar = p[2] != 0;
                    break;
                case Cmd.RespPersonalAnc:
                    if (p.Length >= 1) PersonalAnc = p[0] != 0;
                    break;
                case Cmd.RespGesture:
                    GestureSummary = DescribeGestures(p);
                    _gestures = ParseGestures(p);
                    OnPropertyChanged(nameof(GestureMap));
                    OnPropertyChanged(nameof(GesturesSupported));
                    break;
                case Cmd.GestureAck:
                    break;
                case Cmd.EventWear:
                    ParseWear(p);
                    break;
                case Cmd.RespDual:
                    if (p.Length >= 1)
                    {
                        DualEnabled = p[0] == 1;
                        if (DualEnabled == true) RequestDualList(reset: true);
                        else { _dualDevices = new(); OnPropertyChanged(nameof(DualDevices)); }
                    }
                    break;
                case Cmd.RespDualList:
                    ParseDualList(p);
                    break;
                case Cmd.EventDual:
                    if (DualEnabled == true) RequestDualList(reset: true);
                    break;
                case Cmd.RespCustomEq:
                    {
                        float[] curve = EqFloat.ParseCurve(p);
                        CustomBass = (int)Math.Round(curve[0]);
                        CustomMid = (int)Math.Round(curve[1]);
                        CustomTreble = (int)Math.Round(curve[2]);
                        break;
                    }
                case Cmd.EventEarFit:
                    break;
                case Cmd.RingAck:
                    break; // delivery confirmation only; side/state tracked on send
                case Cmd.RespAdvancedEq:
                    break;
            }
        });
    }

    private void ParseBattery(byte[] p)
    {
        if (p.Length < 1) return;
        int count = p[0];
        int? l = null, r = null, c = null;
        bool cl = false, cr = false, cc = false;
        for (int i = 0; i < count; i++)
        {
            int o = 1 + i * 2;
            if (o + 1 >= p.Length) break;
            byte id = p[o], v = p[o + 1];
            int lvl = v & 0x7F; bool chg = (v & 0x80) != 0;
            switch (id)
            {
                case 0x02: l = lvl; cl = chg; break;
                case 0x03: r = lvl; cr = chg; break;
                case 0x04: c = lvl; cc = chg; break;
            }
        }
        if (l.HasValue) { BatteryLeft = l; ChargingLeft = cl; }
        if (r.HasValue) { BatteryRight = r; ChargingRight = cr; }
        if (c.HasValue) { BatteryCase = c; ChargingCase = cc; }
    }

    private static Dictionary<(byte, byte, byte), byte> ParseGestures(byte[] p)
    {
        var map = new Dictionary<(byte, byte, byte), byte>();
        if (p.Length < 1) return map;
        for (int i = 0; i < p[0]; i++)
        {
            int o = 1 + i * 4;
            if (o + 3 >= p.Length) break;
            map[(p[o], p[o + 1], p[o + 2])] = p[o + 3]; // device, control, gesture -> action
        }
        return map;
    }

    public async Task SetGestureAsync(byte side, byte control, byte gesture, byte action)
    {
        _gestures = new Dictionary<(byte, byte, byte), byte>(_gestures) { [(side, control, gesture)] = action };
        OnPropertyChanged(nameof(GestureMap));
        Fire(Cmd.SetGesture, new byte[] { 0x01, side, control, gesture, action });
        await Task.Delay(250);
        Fire(Cmd.GetGesture); // read back what the buds actually stored
    }

    private static string DescribeGestures(byte[] p)
    {
        if (p.Length < 1) return "";
        return $"{p[0]} mappings";
    }

    // ---- setters (fire-and-forget, buds echo state back) ----
    public Task SetAncAsync(AncMode mode)
    {
        if (!Profile.HasAnc) return Task.CompletedTask;
        Anc = mode; OnPropertyChanged(nameof(AncLabel));
        Fire(Cmd.SetAnc, new byte[] { 0x01, AncWire.ToWire(mode), 0x00 });
        return Task.Delay(150);
    }
    public Task SetEqAsync(int value)
    {
        if (ActiveEq == EqStyle.Listening)
        {
            Listening = (ListeningPreset)value; OnPropertyChanged(nameof(ListeningLabel));
            Fire(Cmd.SetListening, new byte[] { (byte)value, 0x00 });
        }
        else
        {
            LegacyEq = value;
            Fire(Cmd.SetLegacyEq, new byte[] { (byte)value, 0x00 });
        }
        return Task.Delay(150);
    }
    public Task SetListeningAsync(ListeningPreset preset) => SetEqAsync((int)preset);
    public Task SetCustomEqAsync(int bass, int mid, int treble)
    {
        if (!CustomSupported) return Task.CompletedTask;
        bass = Math.Clamp(bass, -6, 6);
        mid = Math.Clamp(mid, -6, 6);
        treble = Math.Clamp(treble, -6, 6);
        CustomBass = bass; CustomMid = mid; CustomTreble = treble;
        Fire(Cmd.SetCustomEq, EqFloat.BuildCurve(bass, mid, treble));
        return Task.Delay(150);
    }
    public Task FireGetCustomEq()
    {
        if (CustomSupported) Fire(Cmd.CustomEqRead);
        return Task.CompletedTask;
    }
    public Task SetBassAsync(bool enabled, int level)
    {
        BassEnabled = enabled; BassLevel = Math.Clamp(level, 1, 5);
        // Most models take level x2 (2..10); three-step models only take 5 or 10.
        byte wire = DeviceCatalog.ThreeStageBass(BaseModel) ? (byte)(BassLevel >= 4 ? 10 : 5) : (byte)(BassLevel * 2);
        Fire(Cmd.SetBass, new byte[] { (byte)(enabled ? 1 : 0), wire });
        return Task.Delay(150);
    }
    public Task SetLatencyAsync(bool on)
    {
        Latency = on;
        Fire(Cmd.SetLatency, on ? new byte[] { 0x01, 0x00 } : new byte[] { 0x02, 0x00 });
        return Task.Delay(150);
    }
    public Task SetInEarAsync(bool on)
    {
        InEar = on;
        Fire(Cmd.SetInEar, new byte[] { 0x01, 0x01, (byte)(on ? 1 : 0) });
        return Task.Delay(150);
    }
    public Task SetPersonalAncAsync(bool on)
    {
        PersonalAnc = on;
        Fire(Cmd.SetPersonalAnc, new byte[] { (byte)(on ? 1 : 0) });
        return Task.Delay(150);
    }
    private bool _ringL, _ringR;
    public bool RingingLeft { get => _ringL; private set => Set(ref _ringL, value); }
    public bool RingingRight { get => _ringR; private set => Set(ref _ringR, value); }

    public Task RingAsync(bool left, bool on)
    {
        if (left) RingingLeft = on; else RingingRight = on;
        Fire(Cmd.Ring, RingPayload(left, on));
        return Task.Delay(150);
    }
    public Task RingStopAsync()
    {
        // Stop BOTH sides: a left-only stop leaves a ringing right bud going,
        // which is exactly what "Stop does nothing" looks like.
        RingingLeft = RingingRight = false;
        if (BaseModel == "B181" || DeviceCatalog.SingleBody(BaseModel)) Fire(Cmd.Ring, RingPayload(true, false));
        else
        {
            Fire(Cmd.Ring, new byte[] { 0x02, 0x00 });
            Fire(Cmd.Ring, new byte[] { 0x03, 0x00 });
        }
        return Task.Delay(150);
    }

    /// <summary>Ring payload per family (ear-web): Ear (1) takes one byte; headphones and
    /// the neckband are one body (device 6); everything else picks a bud (2 left, 3 right).</summary>
    private byte[] RingPayload(bool left, bool on)
    {
        byte v = (byte)(on ? 1 : 0);
        if (BaseModel == "B181") return new[] { v };
        if (DeviceCatalog.SingleBody(BaseModel)) return new byte[] { 0x06, v };
        return new byte[] { (byte)(left ? 0x02 : 0x03), v };
    }
    public Task LaunchEarFitTestAsync()
    {
        if (!Profile.HasEarFit) return Task.CompletedTask;
        Fire(Cmd.EarFitTest, new byte[] { 0x01 });
        return Task.Delay(150);
    }

    public void Dispose() => _rf.Dispose();
}
