// Listening statistics, all local (%AppData%\NothingBuds\stats.json):
//  - every second while sound is reaching the buds: listening time, an
//    estimated loudness, the noise mode and the app that is playing;
//  - every battery change: a sample, for cycle counting and drain rates.
// Feeds the hearing guard, battery health and the weekly report.
//
// Loudness is an estimate, not a measurement: the buds' output peak in dBFS,
// less ~10 dB for music's peak-to-average ratio, plus the volume when the buds
// apply it themselves (absolute volume), on top of the level the buds reach at
// full scale (AppSettings.MaxSpl, ~100 dB SPL for small earbuds).
// Hearing dose follows WHO "Make Listening Safe": 80 dB for 40 h a week,
// halving the allowed time for every +3 dB.

using NothingBuds.Bluetooth;
using System.IO;
using System.Text.Json;

namespace NothingBuds.Services;

public sealed class DayStats
{
    public string Date { get; set; } = "";                   // yyyy-MM-dd, local
    public double ListenSec { get; set; }
    public double LevelSec { get; set; }                     // sum of dB x seconds, for the average
    public double Dose { get; set; }                         // fraction of the WEEKLY allowance used
    public Dictionary<string, double> AncSec { get; set; } = new();
    public Dictionary<string, double> AppSec { get; set; } = new();
    public double AvgDb => ListenSec > 0 ? LevelSec / ListenSec : 0;
}

public sealed class BatterySample
{
    public DateTime T { get; set; }
    public int? L { get; set; }
    public int? R { get; set; }
    public bool ChgL { get; set; }
    public bool ChgR { get; set; }
}

public sealed class StatsStore
{
    public List<DayStats> Days { get; set; } = new();
    public List<BatterySample> Battery { get; set; } = new();
    public string? Alert80Week { get; set; }
    public string? Alert100Week { get; set; }
    public DateTime Since { get; set; } = DateTime.Now;
}

public sealed class Usage : IDisposable
{
    public const double WeeklyAllowanceSec = 40 * 3600; // at 80 dB
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NothingBuds", "stats.json");

    private readonly DeviceManager _devices;
    private readonly System.Threading.Timer _tick;
    private readonly object _lock = new();
    private StatsStore _s;
    private string? _endpointId;
    private DateTime _endpointCheck = DateTime.MinValue, _lastSave = DateTime.UtcNow, _appCheck = DateTime.MinValue;
    private string _app = "Other apps";
    private Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager? _media;

    /// <summary>Latest estimate while listening (dB SPL), or null when silent.</summary>
    public double? NowDb { get; private set; }
    /// <summary>Raised on the hearing-guard thresholds (text for a notification).</summary>
    public event Action<string, string>? Alert;

    public Usage(DeviceManager devices)
    {
        _devices = devices;
        _s = Load();
        _tick = new System.Threading.Timer(_ => Tick(), null, 2000, 1000);
        _ = InitMediaAsync();
    }

    public StatsStore Snapshot()
    {
        lock (_lock) return JsonSerializer.Deserialize<StatsStore>(JsonSerializer.Serialize(_s))!;
    }

    private async Task InitMediaAsync()
    {
        try { _media = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); }
        catch { }
    }

    /// <summary>Called by the app on every battery change of the active device.</summary>
    public void RecordBattery(EarDevice d)
    {
        if (!d.BatteryLeft.HasValue && !d.BatteryRight.HasValue) return;
        lock (_lock)
        {
            var last = _s.Battery.LastOrDefault();
            if (last != null && last.L == d.BatteryLeft && last.R == d.BatteryRight &&
                last.ChgL == d.ChargingLeft && last.ChgR == d.ChargingRight) return;
            _s.Battery.Add(new BatterySample { T = DateTime.Now, L = d.BatteryLeft, R = d.BatteryRight,
                                               ChgL = d.ChargingLeft, ChgR = d.ChargingRight });
            var cutoff = DateTime.Now.AddDays(-120);
            _s.Battery.RemoveAll(b => b.T < cutoff);
        }
    }

    private void Tick()
    {
        try
        {
            var d = _devices.ActiveDevice;
            if (d == null || !d.Connected) { NowDb = null; MaybeSave(); return; }
            if (_endpointId == null || DateTime.UtcNow - _endpointCheck > TimeSpan.FromSeconds(30))
            {
                _endpointId = AudioDevices.BudsOutput(d.Name)?.Id;
                _endpointCheck = DateTime.UtcNow;
            }
            if (_endpointId == null || !AudioDevices.ReadLevel(_endpointId, out float peak, out float volDb, out bool hw)
                || peak < 0.0003f) // below about -70 dBFS: silence
            {
                NowDb = null; MaybeSave(); return;
            }
            double db = AppSettings.Current.MaxSpl + 20 * Math.Log10(peak) - 10 + (hw ? volDb : 0);
            db = Math.Clamp(db, 30, 120);
            NowDb = db;
            if (DateTime.UtcNow - _appCheck > TimeSpan.FromSeconds(5)) { _app = CurrentApp(); _appCheck = DateTime.UtcNow; }
            string anc = !d.Profile.HasAnc ? "No ANC" : d.Anc switch
            {
                AncMode.Transparency => "Transparency",
                AncMode.Off => "Off",
                _ => "ANC",
            };
            double weekBefore, weekAfter;
            lock (_lock)
            {
                weekBefore = WeekDose();
                var day = Today();
                day.ListenSec += 1;
                day.LevelSec += db;
                day.Dose += 1 / (WeeklyAllowanceSec / Math.Pow(2, (db - 80) / 3));
                day.AncSec[anc] = day.AncSec.GetValueOrDefault(anc) + 1;
                day.AppSec[_app] = day.AppSec.GetValueOrDefault(_app) + 1;
                weekAfter = WeekDose();
            }
            if (AppSettings.Current.HearingGuard) CheckAlerts(weekBefore, weekAfter);
            MaybeSave();
        }
        catch (Exception ex) { Log.Info($"Usage tick: {ex.Message}"); }
    }

    private string CurrentApp()
    {
        try
        {
            var sessions = _media?.GetSessions();
            var playing = sessions?.FirstOrDefault(x =>
                !x.SourceAppUserModelId.Contains("NothingBuds", StringComparison.OrdinalIgnoreCase) &&
                x.GetPlaybackInfo().PlaybackStatus == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
            if (playing == null) return "Other apps";
            string id = playing.SourceAppUserModelId.Split('!')[0];
            string name = Path.GetFileNameWithoutExtension(id);
            if (name.Contains('_')) name = name.Split('_')[0]; // packaged apps: SpotifyAB.SpotifyMusic_xyz
            if (name.Contains('.')) name = name.Split('.').Last();
            return string.IsNullOrWhiteSpace(name) ? "Other apps" : char.ToUpper(name[0]) + name[1..];
        }
        catch { return "Other apps"; }
    }

    private void CheckAlerts(double before, double after)
    {
        string week = WeekKey(DateTime.Now);
        if (before < 0.8 && after >= 0.8 && _s.Alert80Week != week)
        {
            lock (_lock) _s.Alert80Week = week;
            Alert?.Invoke("80% of this week's safe listening used",
                "Turning the volume down a few steps doubles the time you have left.");
        }
        if (before < 1.0 && after >= 1.0 && _s.Alert100Week != week)
        {
            lock (_lock) _s.Alert100Week = week;
            Alert?.Invoke("Weekly safe listening limit reached",
                "You've passed the WHO weekly guideline. Give your ears a rest or listen quieter.");
        }
    }

    private DayStats Today()
    {
        string key = DateTime.Now.ToString("yyyy-MM-dd");
        var day = _s.Days.LastOrDefault();
        if (day?.Date != key)
        {
            day = new DayStats { Date = key };
            _s.Days.Add(day);
            var cutoff = DateTime.Now.AddDays(-120).ToString("yyyy-MM-dd");
            _s.Days.RemoveAll(x => string.CompareOrdinal(x.Date, cutoff) < 0);
        }
        return day;
    }

    /// <summary>Dose used over the last 7 days, today included (1.0 = the weekly limit).</summary>
    public double WeekDose()
    {
        string from = DateTime.Now.AddDays(-6).ToString("yyyy-MM-dd");
        lock (_lock) return _s.Days.Where(x => string.CompareOrdinal(x.Date, from) >= 0).Sum(x => x.Dose);
    }

    public static string WeekKey(DateTime t) =>
        $"{System.Globalization.ISOWeek.GetYear(t)}-W{System.Globalization.ISOWeek.GetWeekOfYear(t):00}";

    private void MaybeSave()
    {
        if (DateTime.UtcNow - _lastSave < TimeSpan.FromSeconds(60)) return;
        Save();
    }

    public void Save()
    {
        _lastSave = DateTime.UtcNow;
        try
        {
            string json;
            lock (_lock) json = JsonSerializer.Serialize(_s);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, json);
        }
        catch (Exception ex) { Log.Info($"Stats save failed: {ex.Message}"); }
    }

    private static StatsStore Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<StatsStore>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception ex) { Log.Info($"Stats load failed: {ex.Message}"); }
        return new();
    }

    public void Dispose()
    {
        _tick.Dispose();
        Save();
    }
}

/// <summary>Numbers for the Health page, computed from the stored samples.</summary>
public static class Insights
{
    /// <summary>Charge cycles per bud: every 100% discharged counts as one cycle.</summary>
    public static (double left, double right) Cycles(IReadOnlyList<BatterySample> b, DateTime? since = null)
    {
        double l = 0, r = 0;
        for (int i = 1; i < b.Count; i++)
        {
            if (since != null && b[i].T < since) continue;
            var p = b[i - 1]; var c = b[i];
            if (p.L is int pl && c.L is int cl && !c.ChgL && cl < pl) l += pl - cl;
            if (p.R is int pr && c.R is int cr && !c.ChgR && cr < pr) r += pr - cr;
        }
        return (l / 100, r / 100);
    }

    /// <summary>Battery % used per hour of listening, for one week (null when too little data).</summary>
    public static double? DrainPerHour(StatsStore s, DateTime weekStart)
    {
        var end = weekStart.AddDays(7);
        double used = 0;
        for (int i = 1; i < s.Battery.Count; i++)
        {
            var p = s.Battery[i - 1]; var c = s.Battery[i];
            if (c.T < weekStart || c.T >= end) continue;
            int Drop(int? a, int? b2, bool chg) => a is int x && b2 is int y && !chg && y < x ? x - y : 0;
            used += (Drop(p.L, c.L, c.ChgL) + Drop(p.R, c.R, c.ChgR)) / 2.0;
        }
        double hours = s.Days.Where(d => InWeek(d.Date, weekStart)).Sum(d => d.ListenSec) / 3600;
        return hours >= 1 && used >= 5 ? used / hours : null;
    }

    public static bool InWeek(string date, DateTime weekStart)
    {
        var d = DateTime.ParseExact(date, "yyyy-MM-dd", null);
        return d >= weekStart.Date && d < weekStart.Date.AddDays(7);
    }

    /// <summary>Monday 00:00 of the week containing t.</summary>
    public static DateTime WeekStart(DateTime t)
    {
        int diff = ((int)t.DayOfWeek + 6) % 7;
        return t.Date.AddDays(-diff);
    }

    public static string Hours(double sec) =>
        sec < 60 ? "0 m" : sec < 3600 ? $"{sec / 60:F0} m" : $"{Math.Floor(sec / 3600):F0} h {sec % 3600 / 60:00} m";
}
