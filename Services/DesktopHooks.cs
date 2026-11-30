// Desktop-wide helpers: Ctrl+Alt+N noise-control hotkey, foreground-app
// watcher, and per-app sound profiles that react to it. All run on the UI
// thread (both Win32 hooks need its message loop).

using NothingBuds.Bluetooth;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace NothingBuds.Services;

/// <summary>Global Ctrl+Alt+N: ANC → Transparency → Off → ANC on the active buds.</summary>
public sealed class AncHotkey : IDisposable
{
    private const int HotkeyId = 0x4E42; // "NB"
    private const uint ModAlt = 0x1, ModControl = 0x2, ModNoRepeat = 0x4000, VkN = 0x4E;
    private const int WmHotkey = 0x0312;

    private readonly DeviceManager _devices;
    private HwndSource? _src;
    private AncMode _lastNc = AncMode.High;

    public bool Registered { get; private set; }

    public AncHotkey(DeviceManager devices) => _devices = devices;

    public void SetEnabled(bool on)
    {
        if (on == Registered) return;
        if (on)
        {
            _src ??= new HwndSource(new HwndSourceParameters("NothingBuds.Hotkey")
            { ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */ });
            _src.AddHook(WndProc);
            Registered = RegisterHotKey(_src.Handle, HotkeyId, ModControl | ModAlt | ModNoRepeat, VkN);
            if (!Registered) Log.Info("Ctrl+Alt+N hotkey unavailable (used by another app)");
        }
        else if (_src != null)
        {
            UnregisterHotKey(_src.Handle, HotkeyId);
            _src.RemoveHook(WndProc);
            Registered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            _ = CycleAsync();
        }
        return IntPtr.Zero;
    }

    private async Task CycleAsync()
    {
        var d = _devices.ActiveDevice;
        if (d == null || !d.Connected || !d.Profile.HasAnc) return;
        AncMode next = d.Anc switch
        {
            AncMode.Transparency => AncMode.Off,
            AncMode.Off => _lastNc,
            _ => AncMode.Transparency,
        };
        if (d.Anc is not (AncMode.Transparency or AncMode.Off)) _lastNc = d.Anc;
        Log.Info($"Hotkey: ANC {d.Anc} -> {next}");
        await d.SetAncAsync(next);
    }

    public void Dispose()
    {
        SetEnabled(false);
        _src?.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}

/// <summary>Raises the process name of whichever app comes to the foreground.</summary>
public sealed class ForegroundWatcher : IDisposable
{
    private const uint EventSystemForeground = 0x0003, WinEventOutOfContext = 0x0000;
    private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idChild, uint thread, uint time);
    private readonly WinEventProc _proc; // kept alive: the hook calls it from native code
    private IntPtr _hook;

    public event Action<string>? ForegroundChanged;

    public ForegroundWatcher()
    {
        _proc = OnEvent;
        _hook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _proc, 0, 0, WinEventOutOfContext);
    }

    private void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idChild, uint thread, uint time)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return;
            using var p = Process.GetProcessById((int)pid);
            ForegroundChanged?.Invoke(p.ProcessName);
        }
        catch { /* process gone or access denied */ }
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr hmod, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
}

/// <summary>Applies a rule's ANC / EQ / low-lag while its app is in front, and
/// restores the previous settings once a non-profile app takes over.</summary>
public sealed class AppProfiles
{
    private sealed record Snapshot(AncMode Anc, int Eq, bool Latency);

    private readonly DeviceManager _devices;
    private string? _activeRule;
    private Snapshot? _saved;
    private EarDevice? _savedFor;

    public AppProfiles(DeviceManager devices) => _devices = devices;

    public void OnForeground(string process)
    {
        // Opening our own window must not count as leaving the profile app.
        if (process.Equals("NothingBuds", StringComparison.OrdinalIgnoreCase)) return;
        var d = _devices.ActiveDevice;
        if (d == null || !d.Connected) return;
        if (_savedFor != d) { _saved = null; _activeRule = null; _savedFor = d; }

        var rule = AppSettings.Current.AppProfiles.FirstOrDefault(r =>
            r.Process.Equals(process, StringComparison.OrdinalIgnoreCase));
        if (rule == null)
        {
            if (_saved != null)
            {
                Log.Info($"Profile: left {_activeRule}, restoring");
                _ = ApplyAsync(d, _saved.Anc, _saved.Eq, _saved.Latency);
            }
            _saved = null; _activeRule = null;
            return;
        }
        if (string.Equals(_activeRule, rule.Process, StringComparison.OrdinalIgnoreCase)) return;

        _saved ??= new Snapshot(d.Anc, d.EqValue, d.Latency);
        _activeRule = rule.Process;
        Log.Info($"Profile: {rule}");
        _ = ApplyAsync(d,
            rule.Anc != null ? ToAnc(rule.Anc, _saved.Anc) : _saved.Anc,
            rule.Eq ?? _saved.Eq,
            rule.Latency ?? _saved.Latency);
    }

    private static AncMode ToAnc(string s, AncMode fallbackNc) => s switch
    {
        "Transparency" => AncMode.Transparency,
        "Off" => AncMode.Off,
        // Reuse the user's own ANC strength if they had one, else High.
        _ => fallbackNc is AncMode.Transparency or AncMode.Off ? AncMode.High : fallbackNc,
    };

    private static async Task ApplyAsync(EarDevice d, AncMode anc, int eq, bool latency)
    {
        try
        {
            if (d.Profile.HasAnc && d.Anc != anc) await d.SetAncAsync(anc);
            if (d.EqValue != eq) await d.SetEqAsync(eq);
            if (d.Latency != latency) await d.SetLatencyAsync(latency);
        }
        catch (Exception ex) { Log.Info($"Profile apply failed: {ex.Message}"); }
    }
}
