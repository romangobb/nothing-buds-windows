// Scenes (one-click presets) and Game mode (low lag while a full-screen game
// is in front).

using NothingBuds.Bluetooth;
using System.Runtime.InteropServices;

namespace NothingBuds.Services;

public static class Scenes
{
    public static async Task ApplyAsync(EarDevice d, Scene s, DeviceManager devices)
    {
        if (!d.Connected) return;
        Log.Info($"Scene: {s.Name} ({s.Summary()})");
        try
        {
            if (s.Anc != null && d.Profile.HasAnc)
            {
                var target = s.Anc switch
                {
                    "Transparency" => AncMode.Transparency,
                    "Off" => AncMode.Off,
                    // keep the user's own ANC strength when already cancelling
                    _ => d.Anc is AncMode.Transparency or AncMode.Off ? AncMode.High : d.Anc,
                };
                if (d.Anc != target) await d.SetAncAsync(target);
            }
            if (s.EqLabel != null)
            {
                var opt = d.EqOptions.FirstOrDefault(o => o.Label.Equals(s.EqLabel, StringComparison.OrdinalIgnoreCase));
                if (opt != null && d.EqValue != opt.Value) await d.SetEqAsync(opt.Value);
            }
            if (s.Bass is int b && d.Profile.HasBass)
                await d.SetBassAsync(b > 0, Math.Clamp(b == 0 ? d.BassLevel : b, 1, 5));
            if (s.Latency is bool lat && d.Latency != lat)
            {
                await d.SetLatencyAsync(lat);
                devices.RememberLatency(d.Mac, lat);
            }
        }
        catch (Exception ex) { Log.Info($"Scene failed: {ex.Message}"); }
    }
}

/// <summary>Turns low lag on while a full-screen app (a game) is in front, and back off after.</summary>
public sealed class GameMode
{
    private readonly DeviceManager _devices;
    private bool _active;
    private bool _latencyBefore;

    public GameMode(DeviceManager devices) => _devices = devices;

    public bool Active => _active;

    public void OnForeground(string process)
    {
        if (process.Equals("NothingBuds", StringComparison.OrdinalIgnoreCase)) return;
        var d = _devices.ActiveDevice;
        bool full = AppSettings.Current.GameMode && IsForegroundFullScreen() && !NotAGame(process);
        if (full && !_active && d?.Connected == true)
        {
            _active = true;
            _latencyBefore = d.Latency;
            Log.Info($"Game mode on ({process})");
            if (!d.Latency) _ = d.SetLatencyAsync(true);
        }
        else if (!full && _active)
        {
            _active = false;
            Log.Info("Game mode off");
            if (d?.Connected == true && !_latencyBefore && d.Latency) _ = d.SetLatencyAsync(false);
        }
    }

    // Full-screen video and slides are not games.
    private static bool NotAGame(string p) => p.ToLowerInvariant() is
        "explorer" or "msedge" or "chrome" or "brave" or "firefox" or "opera" or "vlc" or "powerpnt"
        or "applicationframehost" or "video.ui" or "microsoft.media.player" or "spotify";

    private static bool IsForegroundFullScreen()
    {
        IntPtr h = GetForegroundWindow();
        if (h == IntPtr.Zero || !GetWindowRect(h, out var r)) return false;
        var cls = new System.Text.StringBuilder(64);
        GetClassName(h, cls, cls.Capacity);
        if (cls.ToString() is "WorkerW" or "Progman" or "Shell_TrayWnd") return false;
        var screen = System.Windows.Forms.Screen.FromHandle(h).Bounds;
        return r.L <= screen.Left && r.T <= screen.Top && r.R >= screen.Right && r.B >= screen.Bottom;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int L, T, R, B; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
}
