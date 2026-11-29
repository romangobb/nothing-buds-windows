// Windows Core Audio via COM interop (no NuGet): list output endpoints,
// make one the default, mute the default microphone. IPolicyConfig is the
// undocumented-but-stable interface Windows' own Sound settings use to set
// the default device (Win7..11).

using System.Runtime.InteropServices;

namespace NothingBuds.Services;

public sealed record AudioEndpoint(string Id, string Name, bool Active);

public static class AudioDevices
{
    private const int ERender = 0, ECapture = 1;
    private const int RoleConsole = 0, RoleMultimedia = 1, RoleCommunications = 2;
    private const int StateActive = 0x1, StateAll = 0xF;

    public static List<AudioEndpoint> Outputs() => Endpoints(ERender);

    private static List<AudioEndpoint> Endpoints(int flow)
    {
        var list = new List<AudioEndpoint>();
        var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            if (en.EnumAudioEndpoints(flow, StateAll, out var col) != 0) return list;
            col.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                if (col.Item(i, out var dev) != 0) continue;
                dev.GetId(out string id);
                dev.GetState(out int state);
                list.Add(new AudioEndpoint(id, FriendlyName(dev), (state & StateActive) != 0));
                Marshal.ReleaseComObject(dev);
            }
            Marshal.ReleaseComObject(col);
        }
        finally { Marshal.ReleaseComObject(en); }
        return list;
    }

    public static string? DefaultOutputId()
    {
        var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            if (en.GetDefaultAudioEndpoint(ERender, RoleMultimedia, out var dev) != 0) return null;
            dev.GetId(out string id);
            Marshal.ReleaseComObject(dev);
            return id;
        }
        finally { Marshal.ReleaseComObject(en); }
    }

    /// <summary>Default for music and system sounds. Calls (communications role) are left alone.</summary>
    public static bool SetDefaultOutput(string id)
    {
        var pc = (IPolicyConfig)new PolicyConfigClient();
        try
        {
            return pc.SetDefaultEndpoint(id, RoleConsole) == 0
                 & pc.SetDefaultEndpoint(id, RoleMultimedia) == 0;
        }
        finally { Marshal.ReleaseComObject(pc); }
    }

    /// <summary>The buds' stereo output: "Headphones (CMF Buds 2a)", not the hands-free "Headset".</summary>
    public static AudioEndpoint? BudsOutput(string budsName) =>
        Outputs().Where(e => e.Name.Contains($"({budsName})", StringComparison.OrdinalIgnoreCase))
                 .OrderByDescending(e => e.Name.StartsWith("Headphones", StringComparison.OrdinalIgnoreCase))
                 .FirstOrDefault();

    /// <summary>Toggle mute on the default communications mic; returns the new state (null on failure).</summary>
    public static bool? ToggleMicMute()
    {
        var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            if (en.GetDefaultAudioEndpoint(ECapture, RoleCommunications, out var dev) != 0) return null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            dev.Activate(ref iid, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, out object o);
            var vol = (IAudioEndpointVolume)o;
            vol.GetMute(out bool muted);
            vol.SetMute(!muted, Guid.Empty);
            Marshal.ReleaseComObject(vol);
            Marshal.ReleaseComObject(dev);
            return !muted;
        }
        catch (Exception ex) { Log.Info($"Mic mute failed: {ex.Message}"); return null; }
        finally { Marshal.ReleaseComObject(en); }
    }

    private static string FriendlyName(IMMDevice dev)
    {
        try
        {
            if (dev.OpenPropertyStore(0 /* STGM_READ */, out var ps) != 0) return "";
            var key = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
            ps.GetValue(ref key, out var pv);
            string name = pv.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(pv.p) ?? "" : "";
            PropVariantClear(ref pv);
            Marshal.ReleaseComObject(ps);
            return name;
        }
        catch { return ""; }
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant pv);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid fmtid; public int pid;
        public PropertyKey(Guid f, int p) { fmtid = f; pid = p; }
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr p;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] private class PolicyConfigClient { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint ch, float levelDb, Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float level, Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(uint ch, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        [PreserveSig] int GetVolumeStepInfo(out uint step, out uint count);
        [PreserveSig] int VolumeStepUp(Guid ctx);
        [PreserveSig] int VolumeStepDown(Guid ctx);
        [PreserveSig] int QueryHardwareSupport(out uint mask);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    /// <summary>Left/right channel levels (0..1) of one output; 1/1 is normal.</summary>
    public static bool SetBalance(string endpointId, float left, float right)
    {
        var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            if (en.GetDevice(endpointId, out var dev) != 0) return false;
            try
            {
                var iid = typeof(IAudioEndpointVolume).GUID;
                dev.Activate(ref iid, 0x17, IntPtr.Zero, out object v);
                var vol = (IAudioEndpointVolume)v;
                vol.GetChannelCount(out uint n);
                bool ok = n >= 2
                    && vol.SetChannelVolumeLevelScalar(0, Math.Clamp(left, 0, 1), Guid.Empty) == 0
                    && vol.SetChannelVolumeLevelScalar(1, Math.Clamp(right, 0, 1), Guid.Empty) == 0;
                Marshal.ReleaseComObject(v);
                return ok;
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        catch { return false; }
        finally { Marshal.ReleaseComObject(en); }
    }

    /// <summary>What is playing through one output right now: the peak sample (0..1),
    /// the endpoint volume in dB, and whether that volume is applied in the buds
    /// (absolute volume) rather than already in the sample. False when it can't be read.</summary>
    public static bool ReadLevel(string endpointId, out float peak, out float volumeDb, out bool hardwareVolume)
    {
        peak = 0; volumeDb = 0; hardwareVolume = false;
        var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            if (en.GetDevice(endpointId, out var dev) != 0) return false;
            try
            {
                var iidM = typeof(IAudioMeterInformation).GUID;
                dev.Activate(ref iidM, 0x17, IntPtr.Zero, out object m);
                ((IAudioMeterInformation)m).GetPeakValue(out peak);
                Marshal.ReleaseComObject(m);
                var iidV = typeof(IAudioEndpointVolume).GUID;
                dev.Activate(ref iidV, 0x17, IntPtr.Zero, out object v);
                var vol = (IAudioEndpointVolume)v;
                vol.GetMasterVolumeLevel(out volumeDb);
                vol.GetMute(out bool muted);
                if (muted) peak = 0;
                vol.QueryHardwareSupport(out uint hw);
                hardwareVolume = (hw & 1) != 0;
                Marshal.ReleaseComObject(v);
                return true;
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        catch { return false; }
        finally { Marshal.ReleaseComObject(en); }
    }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
        [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
        [PreserveSig] int ResetDeviceFormat(IntPtr a);
        [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
        [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int GetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility(IntPtr a, int b);
    }
}

/// <summary>Makes the buds the default output the moment their audio endpoint
/// appears (they connect), so sound doesn't stay on the laptop speakers.</summary>
public sealed class AudioAutoSwitch : IDisposable
{
    private readonly DeviceManager _devices;
    private readonly System.Threading.Timer _timer;
    private readonly Dictionary<string, bool> _wasActive = new();
    private bool _first = true;

    public AudioAutoSwitch(DeviceManager devices)
    {
        _devices = devices;
        _timer = new System.Threading.Timer(_ => Tick(), null, 1000, 3000);
    }

    /// <summary>True while the buds' audio output exists (buds connected to Windows, in range).</summary>
    public static bool BudsAudioActive(string budsName) =>
        AudioDevices.BudsOutput(budsName)?.Active == true;

    private void Tick()
    {
        try
        {
            foreach (var r in _devices.Remembered.ToList())
            {
                var ep = AudioDevices.BudsOutput(r.Name);
                bool active = ep?.Active == true;
                bool was = _wasActive.TryGetValue(r.Mac, out bool w) && w;
                _wasActive[r.Mac] = active;
                if (_first) Log.Info($"Audio output for {r.Name}: {(ep == null ? "none" : $"{ep.Name}, active={active}")}");
                // Act only on the off->on edge (not at app start), so a manual choice sticks.
                if (_first || !active || was || ep == null || !AppSettings.Current.AutoSwitchAudio) continue;
                if (AudioDevices.DefaultOutputId() == ep.Id) continue;
                bool ok = AudioDevices.SetDefaultOutput(ep.Id);
                Log.Info($"Audio output -> {ep.Name}: {(ok ? "ok" : "failed")}");
            }
            _first = false;
        }
        catch (Exception ex) { Log.Info($"Audio switch: {ex.Message}"); }
    }

    public void Dispose() => _timer.Dispose();
}
