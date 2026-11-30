// App lifecycle: single MainWindow hidden to tray, auto-connect on start,
// left-click tray icon reopens window centered. Close (X), minimize, or
// focus loss hides (taskbar entry only while active); Exit quits.

using NothingBuds.Services;

namespace NothingBuds;

public partial class App : System.Windows.Application
{
    private System.Windows.Forms.NotifyIcon? _tray;
    private MainWindow? _main;
    private AncHotkey? _hotkey;
    private ForegroundWatcher? _foreground;
    private AppProfiles? _profiles;
    private AudioAutoSwitch? _audioSwitch;
    private WalkAwayLock? _walkAway;
    private AutoPause? _autoPause;
    public SmartAnc SmartAnc { get; private set; } = null!;
    public MediaRemote Remote { get; private set; } = null!;
    public BudsRadar Radar { get; } = new();
    public Usage Usage { get; private set; } = null!;
    private GameMode? _gameMode;
    private string? _balloonTarget; // page to open when the notification is clicked
    private NothingBuds.Bluetooth.EarDevice? _trayDevice;
    private IntPtr _trayIconHandle;
    private readonly HashSet<string> _lowAlerted = new();
    public DeviceManager Devices { get; } = new();

    // Single instance: a second launch pings the first to show its window, then exits.
    private const string InstanceName = @"Local\NothingBuds.SingleInstance";
    private const string ShowEventName = @"Local\NothingBuds.Show";
    private static System.Threading.Mutex? _instanceMutex;
    private System.Threading.EventWaitHandle? _showEvent;

    protected override async void OnStartup(System.Windows.StartupEventArgs e)
    {
        _instanceMutex = new System.Threading.Mutex(true, InstanceName, out bool firstInstance);
        if (!firstInstance)
        {
            try
            {
                using var ev = System.Threading.EventWaitHandle.OpenExisting(ShowEventName);
                ev.Set();
            }
            catch { }
            Shutdown();
            return;
        }
        _showEvent = new System.Threading.EventWaitHandle(false,
            System.Threading.EventResetMode.AutoReset, ShowEventName);
        new System.Threading.Thread(() =>
        {
            while (_showEvent.WaitOne())
                Dispatcher.BeginInvoke(ShowCentered);
        }) { IsBackground = true, Name = "single-instance" }.Start();

        base.OnStartup(e);
        Log.Info("OnStartup");
        DispatcherUnhandledException += (_, ev) =>
        {
            Log.Info("UI crash: " + ev.Exception);
            ev.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
            Log.Info("Fatal: " + ev.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        { Log.Info("Task crash: " + ev.Exception); ev.SetObserved(); };
        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;

        SmartAnc = new SmartAnc(Devices);
        Remote = new MediaRemote();
        Usage = new Usage(Devices);
        _main = new MainWindow(Devices);
        _main.Hide();

        SetupTray();

        _hotkey = new AncHotkey(Devices);
        _hotkey.SetEnabled(AppSettings.Current.AncHotkey);
        _profiles = new AppProfiles(Devices);
        _foreground = new ForegroundWatcher();
        _foreground.ForegroundChanged += p => _profiles.OnForeground(p);
        _gameMode = new GameMode(Devices);
        _foreground.ForegroundChanged += p => _gameMode.OnForeground(p);
        // Games often go full screen a moment after they take focus: re-check every 3 s.
        var gameTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        gameTimer.Tick += (_, _) => { if (AppSettings.Current.GameMode || _gameMode.Active) _gameMode.OnForeground(ForegroundProcess()); };
        gameTimer.Start();
        Usage.Alert += (title, body) => Dispatcher.Invoke(() => Notify(title, body, "Health"));
        // Sunday evening: the weekly report is ready.
        var weekly = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        weekly.Tick += (_, _) => CheckWeeklyReport();
        weekly.Start();
        _audioSwitch = new AudioAutoSwitch(Devices);
        _walkAway = new WalkAwayLock(Devices);
        _autoPause = new AutoPause(Devices);
        // Ear detection and the case matter on EVERY connected pair, not just the one on screen.
        Devices.ConnectedDevices.CollectionChanged += (_, ev) =>
        {
            foreach (NothingBuds.Bluetooth.EarDevice d in ev.NewItems ?? Array.Empty<object>())
                d.PropertyChanged += (snd, pe) =>
                {
                    if (snd is NothingBuds.Bluetooth.EarDevice dd && pe.PropertyName is "Connected" or "ChargingLeft" or "ChargingRight" or "BothWorn")
                    {
                        string prop = pe.PropertyName!;
                        Dispatcher.BeginInvoke(() => _autoPause?.OnDeviceChanged(dd, prop));
                    }
                };
        };
        _autoPause.Notice += msg => Dispatcher.BeginInvoke(() =>
        {
            var d = Devices.ActiveDevice;
            if (!AppSettings.Current.Overlay || _main?.IsActive == true) return;
            _overlay ??= new ChangeOverlay();
            _overlay.Flash(msg, d?.Profile.MarketingName ?? "NothingBuds");
        });
        // One-time: an earlier head-tracking test may have left the buds' L/R balance shifted.
        if (!AppSettings.Current.BalanceResetDone)
        {
            foreach (var r in Devices.Remembered)
                if (AudioDevices.BudsOutput(r.Name)?.Id is string id) AudioDevices.SetBalance(id, 1, 1);
            AppSettings.Current.BalanceResetDone = true;
            AppSettings.Current.Save();
        }
        Remote.Feedback += msg => Dispatcher.Invoke(() =>
            _tray?.ShowBalloonTip(1500, "NothingBuds", msg, System.Windows.Forms.ToolTipIcon.None));
        ApplyToggles();
        AppSettings.Changed += () => Dispatcher.Invoke(() =>
        {
            ApplyToggles();
            UpdateTrayText();
        });

        bool minimized = e.Args.Contains("--minimized");
        if (!minimized) ShowCentered();

        // Auto-connect remembered devices (no manual selection screen)
        _ = Task.Run(async () =>
        {
            await Devices.AutoConnectAsync();
            Dispatcher.Invoke(() =>
            {
                UpdateTrayText();
                if (Devices.ConnectedDevices.Count == 0 && !minimized)
                    ShowCentered(); // first run: show Add-device UI
            });
        });
        Devices.Changed += () => Dispatcher.Invoke(BindTrayDevice);
        await Task.CompletedTask;
    }

    private void SetupTray()
    {
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = MakeTrayIcon(null, out _trayIconHandle),
            Text = "NothingBuds",
            Visible = true,
        };
        _tray.Click += (_, ev) =>
        {
            if (ev is System.Windows.Forms.MouseEventArgs me && me.Button == System.Windows.Forms.MouseButtons.Left)
                Dispatcher.Invoke(ShowCentered);
        };
        _tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowCentered);
        _tray.BalloonTipClicked += (_, _) => Dispatcher.Invoke(() =>
        {
            ShowCentered();
            if (_balloonTarget != null) _main?.ShowPage(_balloonTarget);
        });
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Opening += (_, _) => BuildTrayMenu(menu); // fresh state every time it opens
        BuildTrayMenu(menu);
        _tray.ContextMenuStrip = menu;
    }

    private void ApplyToggles()
    {
        var s = AppSettings.Current;
        _hotkey?.SetEnabled(s.AncHotkey);
        SmartAnc.SetEnabled(s.SmartAnc);
        Remote.SetEnabled(s.RemoteMode);
        if (s.Widget)
        {
            if (_widget == null)
            {
                _widget = new BudsWidget();
                _widget.OpenRequested += ShowCentered;
            }
            _widget.Update(Devices.ActiveDevice);
            if (!_widget.IsVisible) _widget.Show();
        }
        else _widget?.Hide();
    }

    // ----- dot-matrix pop-up -----
    private ChangeOverlay? _overlay;
    private BudsWidget? _widget;
    private DateTime _linkUpAt = DateTime.MinValue;
    private NothingBuds.Bluetooth.AncMode? _shownAnc;
    private int? _shownEq;

    /// <summary>Pop up only for real changes made away from the dashboard, never for the
    /// values that stream in right after connecting.</summary>
    private void MaybeFlash(string prop)
    {
        var d = Devices.ActiveDevice;
        if (d == null || !d.Connected) return;
        bool settling = DateTime.UtcNow - _linkUpAt < TimeSpan.FromSeconds(5);
        if (prop == "Anc")
        {
            bool changed = _shownAnc != null && _shownAnc != d.Anc;
            _shownAnc = d.Anc;
            if (!changed || settling) return;
            Flash(d.Anc switch
            {
                NothingBuds.Bluetooth.AncMode.Transparency => "TRANSPARENCY",
                NothingBuds.Bluetooth.AncMode.Off => "NOISE CONTROL OFF",
                _ => $"ANC · {d.Anc.ToString().ToUpperInvariant()}",
            }, d);
        }
        else
        {
            bool changed = _shownEq != null && _shownEq != d.EqValue;
            _shownEq = d.EqValue;
            if (!changed || settling) return;
            var label = d.EqOptions.FirstOrDefault(o => o.Value == d.EqValue)?.Label ?? "Custom";
            Flash($"EQ · {label.ToUpperInvariant()}", d);
        }
    }

    private void Flash(string big, NothingBuds.Bluetooth.EarDevice d)
    {
        if (!AppSettings.Current.Overlay || _main?.IsActive == true) return;
        _overlay ??= new ChangeOverlay();
        _overlay.Flash(big, d.Profile.MarketingName);
    }

    /// <summary>Right-click quick controls: noise mode, EQ, low lag, ring, toggles.</summary>
    private void BuildTrayMenu(System.Windows.Forms.ContextMenuStrip menu)
    {
        menu.Items.Clear();
        var d = Devices.ActiveDevice;
        bool live = d?.Connected == true;
        System.Windows.Forms.ToolStripMenuItem Item(string text, Action act, bool check = false, bool enabled = true)
        {
            var i = new System.Windows.Forms.ToolStripMenuItem(text) { Checked = check, Enabled = enabled };
            i.Click += (_, _) => Dispatcher.Invoke(act);
            return i;
        }

        menu.Items.Add(Item("Open", ShowCentered));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        if (live && d!.Profile.HasAnc)
        {
            bool nc = d.Anc is not (NothingBuds.Bluetooth.AncMode.Transparency or NothingBuds.Bluetooth.AncMode.Off);
            menu.Items.Add(Item("Noise cancelling", () => _ = d.SetAncAsync(NothingBuds.Bluetooth.AncMode.High), nc));
            menu.Items.Add(Item("Transparency", () => _ = d.SetAncAsync(NothingBuds.Bluetooth.AncMode.Transparency),
                d.Anc == NothingBuds.Bluetooth.AncMode.Transparency));
            menu.Items.Add(Item("Noise control off", () => _ = d.SetAncAsync(NothingBuds.Bluetooth.AncMode.Off),
                d.Anc == NothingBuds.Bluetooth.AncMode.Off));
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        }
        if (live)
        {
            var eq = new System.Windows.Forms.ToolStripMenuItem("Equaliser");
            foreach (var o in d!.EqOptions)
            {
                int v = o.Value;
                eq.DropDownItems.Add(Item(o.Label, () => _ = d.SetEqAsync(v), d.EqValue == v));
            }
            menu.Items.Add(eq);
            menu.Items.Add(Item("Low lag mode", () =>
            {
                bool on = !d.Latency;
                _ = d.SetLatencyAsync(on);
                Devices.RememberLatency(d.Mac, on);
            }, d.Latency));
            var ring = new System.Windows.Forms.ToolStripMenuItem("Ring buds");
            ring.DropDownItems.Add(Item("Ring left", () => _ = d.RingAsync(left: true, on: true)));
            ring.DropDownItems.Add(Item("Ring right", () => _ = d.RingAsync(left: false, on: true)));
            ring.DropDownItems.Add(Item("Stop", () => _ = d.RingStopAsync()));
            menu.Items.Add(ring);
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        }
        var s = AppSettings.Current;
        if (live && s.Scenes.Count > 0)
        {
            var scenes = new System.Windows.Forms.ToolStripMenuItem("Scenes");
            foreach (var sc in s.Scenes)
            {
                var scene = sc;
                scenes.DropDownItems.Add(Item(scene.Name, () => _ = Scenes.ApplyAsync(d!, scene, Devices)));
            }
            menu.Items.Add(scenes);
        }
        menu.Items.Add(Item("Mini widget", () => { s.Widget = !s.Widget; s.Save(); }, s.Widget));
        menu.Items.Add(Item("Smart auto-ANC", () => { s.SmartAnc = !s.SmartAnc; s.Save(); }, s.SmartAnc));
        menu.Items.Add(Item("Game mode", () => { s.GameMode = !s.GameMode; s.Save(); }, s.GameMode));
        menu.Items.Add(Item("PC remote mode", () => { s.RemoteMode = !s.RemoteMode; s.Save(); }, s.RemoteMode));
        menu.Items.Add(Item("Walk-away lock", () => { s.WalkAwayLock = !s.WalkAwayLock; s.Save(); }, s.WalkAwayLock));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(Item("Refresh", () => _ = Devices.RefreshActiveAsync()));
        menu.Items.Add(Item("Quit", Quit));
    }

    // Battery and connection changes come from the active device itself.
    private void BindTrayDevice()
    {
        var a = Devices.ActiveDevice;
        _widget?.Update(a);
        if (_trayDevice != a)
        {
            _linkUpAt = DateTime.UtcNow;
            _shownAnc = null; _shownEq = null;
            if (_trayDevice != null) _trayDevice.PropertyChanged -= TrayDevice_Changed;
            _trayDevice = a;
            if (a != null) a.PropertyChanged += TrayDevice_Changed;
        }
        UpdateTrayText();
    }

    public void Notify(string title, string body, string? page = null)
    {
        _balloonTarget = page;
        _tray?.ShowBalloonTip(6000, title, body, System.Windows.Forms.ToolTipIcon.Info);
    }

    private void CheckWeeklyReport()
    {
        var s = AppSettings.Current;
        var now = DateTime.Now;
        if (!s.WeeklyReport || now.DayOfWeek != DayOfWeek.Sunday || now.Hour < 18) return;
        string week = Usage.WeekKey(now);
        if (s.LastReportWeek == week) return;
        s.LastReportWeek = week;
        s.Save();
        double sec = Usage.Snapshot().Days.Where(x => Insights.InWeek(x.Date, Insights.WeekStart(now))).Sum(x => x.ListenSec);
        Notify("Your weekly earbuds report", $"You listened {Insights.Hours(sec)} this week. Click to see the details.", "Health");
    }

    private static string ForegroundProcess()
    {
        try
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch { return ""; }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    private void TrayDevice_Changed(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "BatteryLeft" or "BatteryRight" or "ChargingLeft" or "ChargingRight"
            && s is NothingBuds.Bluetooth.EarDevice bd)
            Usage.RecordBattery(bd);
        if (e.PropertyName is "BatteryLeft" or "BatteryRight" or "ChargingLeft" or "ChargingRight" or "Connected")
            Dispatcher.BeginInvoke(UpdateTrayText);
        if (e.PropertyName == "Connected" && Devices.ActiveDevice?.Connected == true)
        {
            _linkUpAt = DateTime.UtcNow;
            _shownAnc = null; _shownEq = null;
        }
        if (e.PropertyName is "Anc" or "Listening" or "LegacyEq")
        {
            string p = e.PropertyName;
            Dispatcher.BeginInvoke(() => MaybeFlash(p == "Anc" ? "Anc" : "Eq"));
        }
        if (e.PropertyName is "BatteryLeft" or "BatteryRight" or "Connected" or "Anc")
            Dispatcher.BeginInvoke(() => _widget?.Update(Devices.ActiveDevice));
    }

    private void UpdateTrayText()
    {
        if (_tray == null) return;
        UpdateTrayIcon();
        CheckLowBattery();
        var a = Devices.ActiveDevice;
        _tray.Text = a != null && a.Connected
            ? $"NothingBuds - {a.Name} (L:{a.BatteryLeft?.ToString() ?? "-"}% R:{a.BatteryRight?.ToString() ?? "-"}%)"
            : "NothingBuds - disconnected";
        if (_tray.Text.Length >= 64) _tray.Text = _tray.Text[..63];
    }

    public void ShowCentered()
    {
        if (_main == null) return;
        if (!_main.IsVisible) _main.Show();
        _main.WindowState = System.Windows.WindowState.Normal;
        _main.ShowInTaskbar = true;
        _main.Activate();
        // Center on the screen containing the cursor (multi-monitor safe)
        var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        var area = screen.WorkingArea;
        var src = System.Windows.PresentationSource.FromVisual(_main);
        double scaleX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        double scaleY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        _main.Left = area.Left / scaleX + (area.Width / scaleX - _main.Width) / 2;
        _main.Top = area.Top / scaleY + (area.Height / scaleY - _main.Height) / 2;
        _main.Topmost = true; _main.Topmost = false;
        _main.Focus();
    }

    public void HideToTray() => _main?.Hide();

    /// <summary>Lower bud's battery on the tray glyph (plain "N" when off or unknown).</summary>
    private void UpdateTrayIcon()
    {
        var a = Devices.ActiveDevice;
        int? level = null;
        if (AppSettings.Current.TrayBattery && a != null && a.Connected)
        {
            var known = new[] { a.BatteryLeft, a.BatteryRight }.Where(v => v.HasValue).Select(v => v!.Value).ToList();
            if (known.Count > 0) level = known.Min();
        }
        var icon = MakeTrayIcon(level, out IntPtr handle);
        var old = _trayIconHandle;
        _tray!.Icon = icon;
        _trayIconHandle = handle;
        if (old != IntPtr.Zero) DestroyIcon(old);
    }

    /// <summary>One notification per bud when it drops to 15%; re-arms above 20% or on charge.</summary>
    private void CheckLowBattery()
    {
        var a = Devices.ActiveDevice;
        if (a == null || !a.Connected || !AppSettings.Current.LowBatteryAlert) return;
        void Check(string side, int? lvl, bool charging)
        {
            string key = a.Mac + side;
            if (lvl == null) return;
            if (charging || lvl > 20) { _lowAlerted.Remove(key); return; }
            if (lvl <= 15 && _lowAlerted.Add(key))
                _tray?.ShowBalloonTip(5000, "Earbuds battery low",
                    $"{a.Profile.MarketingName}: {side} bud at {lvl}%", System.Windows.Forms.ToolTipIcon.Warning);
        }
        Check("left", a.BatteryLeft, a.ChargingLeft);
        Check("right", a.BatteryRight, a.ChargingRight);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    /// <summary>Nothing-style tray glyph: ink tile, paper "N", signal-red dot.</summary>
    private static System.Drawing.Icon MakeTrayIcon(int? battery, out IntPtr handle)
    {
        var bmp = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.Transparent);
            using var ink = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(6, 8, 10));
            g.FillRectangle(ink, 0, 0, 32, 32);
            using var paper = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(240, 242, 242));
            using var font = new System.Drawing.Font(System.Drawing.FontFamily.GenericSansSerif,
                17, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
            var sf = new System.Drawing.StringFormat
            {
                Alignment = System.Drawing.StringAlignment.Center,
                LineAlignment = System.Drawing.StringAlignment.Center
            };
            using var red = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(215, 25, 33));
            if (battery is int b)
            {
                // Battery number fills the tile; red when low.
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using var numFont = new System.Drawing.Font(System.Drawing.FontFamily.GenericSansSerif,
                    b >= 100 ? 14 : 19, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
                g.DrawString(b.ToString(), numFont, b <= 15 ? red : paper,
                    new System.Drawing.RectangleF(-2, 1, 36, 30), sf);
            }
            else
            {
                g.DrawString("N", font, paper, new System.Drawing.RectangleF(0, 1, 32, 30), sf);
                g.FillEllipse(red, 23, 3, 6, 6);
            }
        }
        handle = bmp.GetHicon();
        bmp.Dispose();
        return System.Drawing.Icon.FromHandle(handle); // caller destroys handle when replaced
    }

    private void Quit()
    {
        _hotkey?.Dispose();
        _foreground?.Dispose();
        _audioSwitch?.Dispose();
        SmartAnc?.Dispose();
        Usage?.Dispose();
        Remote?.Dispose();
        Radar.Dispose();
        if (_tray != null) _tray.Visible = false;
        Devices.Dispose();
        _tray?.Dispose();
        Shutdown();
    }

    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        Usage?.Save();
        if (_tray != null) _tray.Visible = false;
        Devices.Dispose();
        base.OnExit(e);
    }
}
