// Pause every playing app when the buds come off, resume when they're back.
// The CMF Buds 2a have no in-ear sensor, so "off" means what the buds can
// report: a bud goes into the case (it starts charging) or the buds disconnect.
// Pauses every Windows media session (Spotify, browsers, players), not just one,
// and resumes only what it paused, within 10 minutes.

using NothingBuds.Bluetooth;
using Windows.Media.Control;

namespace NothingBuds.Services;

public sealed class AutoPause
{
    private static readonly TimeSpan ResumeWindow = TimeSpan.FromMinutes(10);
    private GlobalSystemMediaTransportControlsSessionManager? _media;
    private readonly HashSet<string> _pausedApps = new();
    private DateTime _pausedAt = DateTime.MinValue;
    private DateTime _settleUntil = DateTime.MinValue;
    private bool _inCase;

    /// <summary>For the pop-up: "Paused 2 apps" / "Resumed".</summary>
    public event Action<string>? Notice;

    public AutoPause(DeviceManager devices)
    {
        devices.LinkLost += dev => { _ = PauseAllAsync("the buds disconnected"); };
        _ = InitAsync();
    }

    private async Task InitAsync()
    {
        try { _media = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); }
        catch (Exception ex) { Log.Info($"Auto-pause unavailable: {ex.Message}"); }
    }

    /// <summary>Called on the active device's property changes.</summary>
    public void OnDeviceChanged(EarDevice d, string? prop)
    {
        if (prop == "Connected")
        {
            if (!d.Connected) return;
            // Values that stream in right after connecting are a baseline, not a change.
            _settleUntil = DateTime.UtcNow.AddSeconds(4);
            _inCase = d.ChargingLeft || d.ChargingRight;
            if (!_inCase) _ = ResumeAsync("the buds are back");
            return;
        }
        if (prop == "BothWorn" && d.BothWorn is bool worn)
        {
            // Real ear detection (buds that have the sensor): the most precise signal.
            if (!worn) _ = PauseAllAsync("a bud came out of your ear");
            else _ = ResumeAsync("both buds are back in");
            return;
        }
        if (prop is not ("ChargingLeft" or "ChargingRight")) return;
        bool inCase = d.ChargingLeft || d.ChargingRight;
        if (DateTime.UtcNow < _settleUntil) { _inCase = inCase; return; }
        if (inCase && !_inCase) _ = PauseAllAsync("a bud went into the case");
        else if (!inCase && _inCase) _ = ResumeAsync("both buds are out");
        _inCase = inCase;
    }

    private static bool Ours(GlobalSystemMediaTransportControlsSession s) =>
        s.SourceAppUserModelId.Contains("NothingBuds", StringComparison.OrdinalIgnoreCase);

    private async Task PauseAllAsync(string why)
    {
        if (!AppSettings.Current.PauseOnRemove || _media == null) return;
        int n = 0;
        try
        {
            foreach (var s in _media.GetSessions())
            {
                if (Ours(s)) continue;
                if (s.GetPlaybackInfo().PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) continue;
                if (await s.TryPauseAsync()) { _pausedApps.Add(s.SourceAppUserModelId); n++; }
            }
        }
        catch (Exception ex) { Log.Info($"Auto-pause: {ex.Message}"); }
        if (n == 0) return;
        _pausedAt = DateTime.UtcNow;
        Log.Info($"Auto-pause: {why}, paused {n} app(s)");
        Notice?.Invoke(n == 1 ? "PAUSED" : $"PAUSED {n} APPS");
    }

    private async Task ResumeAsync(string why)
    {
        if (_pausedApps.Count == 0 || _media == null) return;
        if (DateTime.UtcNow - _pausedAt > ResumeWindow) { _pausedApps.Clear(); return; }
        int n = 0;
        try
        {
            foreach (var s in _media.GetSessions())
            {
                if (!_pausedApps.Contains(s.SourceAppUserModelId)) continue;
                if (s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused
                    && await s.TryPlayAsync()) n++;
            }
        }
        catch (Exception ex) { Log.Info($"Auto-resume: {ex.Message}"); }
        _pausedApps.Clear();
        if (n == 0) return;
        Log.Info($"Auto-pause: {why}, resumed {n} app(s)");
        Notice?.Invoke("PLAYING AGAIN");
    }
}
