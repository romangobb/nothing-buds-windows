using NothingBuds.Bluetooth;
using NothingBuds.Services;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using ComboBox = System.Windows.Controls.ComboBox;
using Orientation = System.Windows.Controls.Orientation;

namespace NothingBuds;

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private readonly DeviceManager _devices;
    private EarDevice? _bound;
    private bool _syncing;
    private List<ScannedDevice> _lastScan = new();

    public MainWindow(DeviceManager devices)
    {
        _devices = devices;
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            // Dark title bar to match the app + Windows dark theme
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, 4);
            }
            catch { }
        };

        try { AutoStartCheck.IsChecked = AutoStart.IsEnabled(); } catch { }
        BuildGestureGrid();
        InitProfileEditors();
        InitSmartFeatures();
        InitNowPlaying();
        BuildScenes();

        _devices.Changed += RefreshAll;
        _devices.ConnectedDevices.CollectionChanged += (_, _) =>
            Dispatcher.Invoke(RefreshAll);
        Closing += (_, e) =>
        {
            e.Cancel = true;
            ShowInTaskbar = false;
            Hide(); // background tray app: X hides, Quit exits
        };
        // Panel behavior: taskbar entry only while active. Focus loss,
        // minimize, or X hides to tray; tray reopens (and refreshes).
        Activated += (_, _) =>
        {
            ShowInTaskbar = true;
            RefreshIfStale();
        };
        Deactivated += (_, _) =>
        {
            ShowInTaskbar = false;
            Hide();
        };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
                ShowInTaskbar = false;
                Hide();
            }
        };
        ScanResults.MouseDoubleClick += ScanResults_DoubleClick;

        RefreshAll();
    }

    private void RefreshAll()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(RefreshAll); return; }

        // Multi-device switch: only visible with 2+ connected (mobile-app style)
        var connected = _devices.ConnectedDevices.ToList();
        DeviceSwitcherPanel.Visibility =
            connected.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        _syncing = true;
        try
        {
            DeviceCombo.ItemsSource = null;
            DeviceCombo.ItemsSource = connected;
            DeviceCombo.SelectedItem = _devices.ActiveDevice;
        }
        finally { _syncing = false; }

        RememberedList.ItemsSource = null;
        RememberedList.ItemsSource =
            _devices.Remembered.Select(r => $"{r.Name}  ({r.Mac})").ToList();

        var active = _devices.ActiveDevice;
        if (_bound != active)
        {
            if (_bound != null) _bound.PropertyChanged -= Active_Changed;
            _bound = active;
            if (_bound != null) _bound.PropertyChanged += Active_Changed;
        }
        UpdateFromDevice();
    }

    private void Active_Changed(object? sender, PropertyChangedEventArgs e) =>
        Dispatcher.Invoke(UpdateFromDevice);

    private void UpdateFromDevice()
    {
        var d = _devices.ActiveDevice;
        _syncing = true;
        try
        {
            bool live = d?.Connected == true;
            // Device controls need the link; the radar and pages stay usable.
            foreach (var el in new UIElement[] { NoiseCard, FindButtons, RingStop, QuickCard, EqCard, BassCard, GestureCard, SceneCard, DualCard })
                el.IsEnabled = live;
            UpdateLinkState(d, live);
            if (d == null)
            {
                DeviceNameText.Text = _devices.Remembered.Count == 0 ? "No earbuds yet" : "Earbuds";
                StatusText.Text = _devices.State;
                FirmwareText.Text = "Firmware —";
                SetBattery(BattLRun, BattBarL, BattLLabel, "Left bud", null, false);
                SetBattery(BattRRun, BattBarR, BattRLabel, "Right bud", null, false);
                SetBattery(null, BattBarCase, BattCaseLabel, "Case", null, false);
                BattCaseText.Text = "—";
                AncSub.Text = "—";
                BassSub.Text = "—";
                SoundSummary.Text = "—";
                return;
            }
            var p = d.Profile;
            DeviceNameText.Text = p.MarketingName;
            StatusText.Text = live ? "Connected" : "Out of reach, reconnecting by itself";
            FirmwareText.Text = string.IsNullOrEmpty(d.Firmware) ? "Firmware —" : $"Firmware {d.Firmware}";
            SetBattery(BattLRun, BattBarL, BattLLabel, "Left bud", d.BatteryLeft, d.ChargingLeft);
            SetBattery(BattRRun, BattBarR, BattRLabel, "Right bud", d.BatteryRight, d.ChargingRight);
            SetBattery(null, BattBarCase, BattCaseLabel, "Case", d.BatteryCase, d.ChargingCase);
            BattCaseText.Text = d.BatteryCase.HasValue ? $"{d.BatteryCase}%" : "—";
            SoundSummary.Text = (p.HasBass && d.BassEnabled ? $"{EqLabel(d)} · Ultra bass {d.BassLevel}" : EqLabel(d))
                              + (d.Latency ? " · Low lag" : "");

            // Feature gating per model profile.
            NoiseCard.Visibility = p.HasAnc ? Visibility.Visible : Visibility.Collapsed;
            BassCard.Visibility = p.HasBass ? Visibility.Visible : Visibility.Collapsed;
            InEarCheck.Visibility = p.HasInEar ? Visibility.Visible : Visibility.Collapsed;
            PersonalAncCheck.Visibility = p.HasPersonalAnc ? Visibility.Visible : Visibility.Collapsed;

            UpdateHeroImages(d);
            SetAnc(d.Anc);
            AncSub.Text = AncSubtitle(d.Anc);
            SyncEqGrid(d);
            UpdateEqLayout(d);
            BassEnable.IsChecked = d.BassEnabled;
            PaintBass(d.BassLevel, d.BassEnabled);
            BassSub.Text = d.BassEnabled ? $"On · Level {d.BassLevel}" : "Off";
            RingL.Content = d.RingingLeft ? "Stop left" : "Ring left";
            RingR.Content = d.RingingRight ? "Stop right" : "Ring right";
            InEarCheck.IsChecked = d.InEar;
            PersonalAncCheck.IsChecked = d.PersonalAnc;
            LatencyCheck.IsChecked = d.Latency;
            SyncGestures(d);
            SyncDual(d);
        }
        finally { _syncing = false; }
    }

    private string _dotsFor = "";
    private void UpdateHeroImages(EarDevice d)
    {
        var p = d.Profile;
        bool single = p.SingleImage;
        BudPairGrid.Visibility = (p.ImagePrefix != null && !single) ? Visibility.Visible : Visibility.Collapsed;
        BudImgSingle.Visibility = (p.ImagePrefix != null && single) ? Visibility.Visible : Visibility.Collapsed;
        if (p.ImagePrefix == null) { ColorDots.Children.Clear(); _dotsFor = ""; return; }
        if (!single)
        {
            SetImage(BudImgL, d.ImageLeft);
            SetImage(BudImgR, d.ImageRight);
        }
        else SetImage(BudImgSingle, d.ImageSingle);
        string key = d.Mac + "|" + p.ModelId + "|" + d.SelectedColor;
        if (key != _dotsFor) { BuildColorDots(d); _dotsFor = key; }
    }

    private static void SetImage(System.Windows.Controls.Image img, string? rel)
    {
        try
        {
            if ((img.Tag as string) == rel) return;
            img.Tag = rel;
            img.Source = rel == null ? null
                : new System.Windows.Media.Imaging.BitmapImage(
                    new Uri($"pack://application:,,,/{rel}"));
        }
        catch { img.Source = null; }
    }

    private void BuildColorDots(EarDevice d)
    {
        ColorDots.Children.Clear();
        var colors = d.Profile.Colors;
        if (colors.Length <= 1) return;
        foreach (string c in colors)
        {
            string color = c; // closure copy
            var btn = new System.Windows.Controls.Button
            {
                Width = 26, Height = 26, Margin = new Thickness(2, 0, 2, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = color,
                MinHeight = 0, Padding = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
            };
            // Flat template: skip the global pill-button chrome.
            var root = new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
            root.SetValue(System.Windows.Controls.Border.BackgroundProperty,
                System.Windows.Media.Brushes.Transparent);
            var presenter = new FrameworkElementFactory(typeof(System.Windows.Controls.ContentPresenter));
            presenter.SetValue(System.Windows.Controls.ContentPresenter.HorizontalAlignmentProperty,
                System.Windows.HorizontalAlignment.Center);
            presenter.SetValue(System.Windows.Controls.ContentPresenter.VerticalAlignmentProperty,
                System.Windows.VerticalAlignment.Center);
            root.AppendChild(presenter);
            btn.Template = new System.Windows.Controls.ControlTemplate(typeof(System.Windows.Controls.Button))
            {
                VisualTree = root,
            };
            var ring = new System.Windows.Controls.Border
            {
                Width = 24, Height = 24, CornerRadius = new System.Windows.CornerRadius(12),
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(color == d.SelectedColor ? 2 : (NeedsOutline(color) ? 1 : 0)),
                BorderBrush = color == d.SelectedColor
                    ? System.Windows.Media.Brushes.White
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x6e, 0x72, 0x76)),
                Child = new System.Windows.Shapes.Ellipse
                {
                    Width = 16, Height = 16, Fill = ColorDotBrush(color),
                },
            };
            btn.Content = ring;
            btn.Click += (_, _) =>
            {
                var dev = _devices.ActiveDevice;
                if (dev == null) return;
                dev.SelectedColor = color;
                _devices.RememberColor(dev.Mac, color);
                UpdateHeroImages(dev);
            };
            ColorDots.Children.Add(btn);
        }
    }

    private static System.Windows.Media.Brush ColorDotBrush(string color) =>
        color.ToLowerInvariant().Replace(" ", "") switch
        {
            "black" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0x00, 0x00)),
            "darkgrey" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3a, 0x3d, 0x40)),
            "white" => System.Windows.Media.Brushes.WhiteSmoke,
            "orange" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xe8, 0x6a, 0x1f)),
            "blue" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3a, 0x6e, 0xa5)),
            "green" or "lightgreen" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x9d, 0xbe, 0x8c)),
            "yellow" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xe8, 0xc5, 0x1f)),
            "grey" or "gray" or "lightgrey" => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xb9, 0xbd, 0xc2)),
            _ => System.Windows.Media.Brushes.Gray,
        };

    /// <summary>Dark fills need a permanent hairline or they melt into the card.</summary>
    private static bool NeedsOutline(string color) =>
        color.ToLowerInvariant().Replace(" ", "") switch
        {
            "black" or "darkgrey" => true,
            _ => false,
        };

    private string _eqGridKey = "";

    private void SyncEqGrid(EarDevice d)
    {
        var opts = d.EqOptions;
        string key = d.Mac + "|" + d.Profile.ModelId + "|" + (int)d.ActiveEq + "|" + opts.Count;
        if (key != _eqGridKey)
        {
            _eqGridKey = key;
            // First preset lives in the title row, right of "Equaliser".
            var hg = new System.Windows.Controls.Grid();
            // Bottom 2 + template 2 + button 4 = 8: same gap as between grid rows.
            hg.Margin = new System.Windows.Thickness(0, 0, 0, 2);
            hg.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition
                { Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
            hg.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition
                { Width = System.Windows.GridLength.Auto });
            var title = new System.Windows.Controls.TextBlock
            {
                Text = "Equaliser",
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                // Explicit: the global TextBlock style (Inter) beats the
                // GroupBox header's inherited NType, which shrank the title.
                Style = (System.Windows.Style)FindResource("CardTitle"),
            };
            var head = MakeEqPreset(opts[0]);
            head.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            head.Margin = new System.Windows.Thickness(0);
            _eqHead = head;
            hg.Children.Add(title);
            hg.Children.Add(head);
            System.Windows.Controls.Grid.SetColumn(head, 1);
            EqCard.Header = hg;

            EqPresetBox.Children.Clear();
            bool hasCustomFooter = opts.Count > 0 && opts[^1].Value == d.CustomValue;
            var cells = opts.Skip(1).Take(opts.Count - (hasCustomFooter ? 2 : 1)).ToList();
            // Custom is a standard-size cell completing the last row
            // (right of Classical), not a full-width footer.
            if (hasCustomFooter) cells.Add(opts[^1]);
            if (cells.Count > 0)
            {
                var ug = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
                foreach (var o in cells) ug.Children.Add(MakeEqPreset(o));
                EqPresetBox.Children.Add(ug);
            }
        }
        UpdateEqHeadWidth();
        foreach (var rb in EqPresetRadios())
            rb.IsChecked = rb.Tag is int v && v == d.EqValue;
    }

    private System.Windows.Controls.RadioButton? _eqHead;

    /// <summary>Title-row pill spans 2 grid cells: 2 buttons + the gap
    /// between them (2*cell - 2*button-margin).</summary>
    private void UpdateEqHeadWidth()
    {
        if (_eqHead == null) return;
        double box = EqPresetBox.ActualWidth;
        if (box > 0) _eqHead.Width = box * 2 / 3 - 8;
    }

    private void EqPresetBox_Resize(object sender, SizeChangedEventArgs e) =>
        UpdateEqHeadWidth();

    private System.Collections.Generic.IEnumerable<System.Windows.Controls.RadioButton> EqPresetRadios()
    {
        if (EqCard.Header is System.Windows.Controls.Grid hg)
            foreach (var rb in hg.Children.OfType<System.Windows.Controls.RadioButton>())
                yield return rb;
        foreach (var rb in EqPresetBox.Children.OfType<System.Windows.Controls.RadioButton>())
            yield return rb;
        foreach (var ug in EqPresetBox.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>())
            foreach (var rb in ug.Children.OfType<System.Windows.Controls.RadioButton>())
                yield return rb;
    }

    private System.Windows.Controls.RadioButton MakeEqPreset(EqOption o)
    {
        var rb = new System.Windows.Controls.RadioButton
        {
            Content = o.Label,
            Tag = o.Value,
            GroupName = "EQPRESET",
            Style = (System.Windows.Style)FindResource("AncLevel"),
            FontFamily = (System.Windows.Media.FontFamily)FindResource("Inter"),
            FontSize = 12,
            Margin = new Thickness(4),
            MinHeight = 40,
        };
        rb.Checked += EqPreset_Checked;
        return rb;
    }

    private async void EqPreset_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        if (sender is not System.Windows.Controls.RadioButton rb) return;
        if (!rb.IsChecked.GetValueOrDefault() || rb.Tag is not int v) return;
        var dev = _devices.ActiveDevice;
        await dev.SetEqAsync(v);
        if (v == dev.CustomValue) await dev.FireGetCustomEq();
    }

    private void UpdateEqLayout(EarDevice d)
    {
        bool custom = d.IsCustomMode && d.CustomSupported;
        // The saved custom curve is always shown; it is editable only on Custom.
        EqSliders.Visibility = d.CustomSupported ? Visibility.Visible : Visibility.Collapsed;
        EqSliders.IsEnabled = custom;
        EqSliders.Opacity = custom ? 1 : 0.45;
        EqHint.Visibility = d.CustomSupported ? Visibility.Visible : Visibility.Collapsed;
        EqHint.Text = custom
            ? "Your custom curve: drag a fader, from -6 to +6."
            : "Your saved custom curve. Pick Custom to use and edit it.";
        if (!(EqTrackBass.IsMouseCaptured || EqTrackMid.IsMouseCaptured || EqTrackTreble.IsMouseCaptured))
        {
            _eqB = d.CustomBass;
            _eqM = d.CustomMid;
            _eqT = d.CustomTreble;
            RefreshEqFaders();
        }
    }

    private static string FmtEq(double v) => (v > 0 ? "+" : "") + v.ToString("0");

    // --- Custom-EQ vertical faders: same physics/design as the Ultra Bass
    // bar, rotated: press/drag anywhere on the track, snap to integer
    // -6..+6, white fill from the zero middle, white knob circle at the
    // value end (bare circle at 0, line length zero), debounced commit.
    private int _eqB, _eqM, _eqT;
    private const double EqKnob = 11.0;
    private const double EqR = 8.5;

    private (System.Windows.Controls.Grid track, System.Windows.Controls.Canvas dots,
             System.Windows.Controls.Border fill) EqParts(string tag) => tag switch
    {
        "M" => (EqTrackMid, EqDotsMid, EqFillMid),
        "T" => (EqTrackTreble, EqDotsTreble, EqFillTreble),
        _ => (EqTrackBass, EqDotsBass, EqFillBass),
    };

    private int EqVal(string tag) => tag switch { "M" => _eqM, "T" => _eqT, _ => _eqB };

    private void RefreshEqFaders()
    {
        EqValBass.Text = FmtEq(_eqB);
        EqValMid.Text = FmtEq(_eqM);
        EqValTreble.Text = FmtEq(_eqT);
        PaintEq("B"); PaintEq("M"); PaintEq("T");
    }

    private void PaintEq(string tag)
    {
        var (track, _, fill) = EqParts(tag);
        double h = track.ActualHeight;
        double w = track.ActualWidth;
        if (h <= 0) return;
        int v = EqVal(tag);
        double y0 = h / 2;
        double travel = y0 - EqR / 3 - EqKnob / 2;
        double yc = y0 - v / 6.0 * travel;
        double top = Math.Min(yc, y0) - EqKnob / 2;
        double bottom = Math.Max(yc, y0) + EqKnob / 2;
        fill.Height = bottom - top;
        fill.Margin = new Thickness(0, top, 0, 0);
        PaintEqDots(tag, w, y0, travel);
    }

    private readonly System.Collections.Generic.Dictionary<string,
        System.Collections.Generic.List<System.Windows.Shapes.Ellipse>> _eqDots = new();

    /// <summary>Muted step dots at -6..-1/+1..+6 (no zero dot: the fill's
    /// rounded caps always cover the middle). Fill paints over dots it
    /// reaches, same as the bass bar.</summary>
    private void PaintEqDots(string tag, double w, double y0, double travel)
    {
        var (_, canvas, _) = EqParts(tag);
        if (!_eqDots.TryGetValue(tag, out var list))
        {
            list = new System.Collections.Generic.List<System.Windows.Shapes.Ellipse>();
            var muted = (System.Windows.Media.Brush)FindResource("MutedBrush");
            for (int i = 0; i < 12; i++)
            {
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 4, Height = 4, Fill = muted,
                };
                list.Add(dot);
                canvas.Children.Add(dot);
            }
            _eqDots[tag] = list;
        }
        double left = Math.Max((w - 4) / 2, 0);
        int i2 = 0;
        for (int v = -6; v <= 6 && i2 < list.Count; v++)
        {
            if (v == 0) continue;
            double yc = y0 - v / 6.0 * travel;
            System.Windows.Controls.Canvas.SetLeft(list[i2], left);
            System.Windows.Controls.Canvas.SetTop(list[i2], yc - 2);
            i2++;
        }
    }

    private void EqTrack_Resize(object sender, SizeChangedEventArgs e) =>
        RefreshEqFaders();

    private void EqTrack_Press(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is System.Windows.UIElement el)
        {
            el.CaptureMouse();
            if (sender is FrameworkElement fe && fe.Tag is string tag)
                EqTrack_Set(tag, e);
            e.Handled = true;
        }
    }

    private void EqTrack_Move(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is System.Windows.UIElement el && el.IsMouseCaptured &&
            sender is FrameworkElement fe && fe.Tag is string tag)
            EqTrack_Set(tag, e);
    }

    private void EqTrack_Release(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is System.Windows.UIElement el && el.IsMouseCaptured)
            el.ReleaseMouseCapture();
    }

    private void EqTrack_Set(string tag, System.Windows.Input.MouseEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        var (track, _, _) = EqParts(tag);
        double h = Math.Max(track.ActualHeight, 1);
        double y = e.GetPosition(track).Y;
        double y0 = h / 2;
        double travel = Math.Max(y0 - EqR / 3 - EqKnob / 2, 1);
        int v = Math.Clamp((int)Math.Round((y0 - y) / travel * 6), -6, 6);
        Services.Log.Info($"Eq tap {tag} y={y:F1} h={h:F1} -> v={v}");
        switch (tag)
        {
            case "M": _eqM = v; break;
            case "T": _eqT = v; break;
            default: _eqB = v; break;
        }
        RefreshEqFaders();
        CommitEqDebounced();
    }

    private System.Threading.CancellationTokenSource? _eqCts;
    private void CommitEqDebounced()
    {
        _eqCts?.Cancel();
        var cts = _eqCts = new System.Threading.CancellationTokenSource();
        var dev = _devices.ActiveDevice;
        if (dev == null) return;
        int b = _eqB, m = _eqM, t = _eqT;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, cts.Token);
                await dev.SetCustomEqAsync(b, m, t);
            }
            catch (TaskCanceledException) { }
        });
    }

    /// <summary>One node of the battery strip: figure, bar, label (+ "charging").
    /// The bar turns signal red at 15% or below; a missing value is a dash.</summary>
    private void SetBattery(System.Windows.Documents.Run? figure, System.Windows.Controls.ProgressBar bar,
                            TextBlock label, string name, int? v, bool charging)
    {
        if (figure != null) figure.Text = v.HasValue ? $"{v}%" : "—";
        bar.Value = v ?? 0;
        bool low = v is <= 15 && !charging;
        bar.Foreground = low ? (System.Windows.Media.Brush)FindResource("RedBrush") : System.Windows.Media.Brushes.White;
        label.Text = charging && v.HasValue ? $"{name} · charging" : name;
    }

    private static string EqLabel(EarDevice d) =>
        d.EqOptions.FirstOrDefault(o => o.Value == d.EqValue)?.Label ?? "—";

    /// <summary>Top bar: dot + words for the link; sidebar footer: both buds' battery.</summary>
    private void UpdateLinkState(EarDevice? d, bool live)
    {
        LinkDot.Fill = live ? System.Windows.Media.Brushes.White : (System.Windows.Media.Brush)FindResource("FaintBrush");
        LinkText.Text = d == null ? "No earbuds connected"
                      : live ? $"{d.Profile.MarketingName} connected" : $"{d.Profile.MarketingName} · reconnecting";
        SideBattery.Text = d != null && live && (d.BatteryLeft.HasValue || d.BatteryRight.HasValue)
            ? $"L {d.BatteryLeft?.ToString() ?? "—"}%   R {d.BatteryRight?.ToString() ?? "—"}%"
            : "";
    }

    // ----- navigation -----
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageOverview == null) return; // fires during InitializeComponent
        var pages = new (System.Windows.Controls.RadioButton nav, FrameworkElement page, string title)[]
        {
            (NavOverview, PageOverview, "Overview"),
            (NavSound, PageSound, "Sound"),
            (NavControls, PageControls, "Touch & remote"),
            (NavAuto, PageAuto, "Automation"),
            (NavHealth, PageHealth, "Health & stats"),
            (NavDevices, PageDevices, "Devices & app"),
        };
        foreach (var (nav, page, title) in pages)
        {
            bool on = nav.IsChecked == true;
            page.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on) PageTitle.Text = title;
        }
        if (NavHealth.IsChecked == true) StartHealthRefresh();
    }

    private void GoSound_Click(object sender, RoutedEventArgs e) => NavSound.IsChecked = true;
    private void GoAuto_Click(object sender, RoutedEventArgs e) => NavAuto.IsChecked = true;

    // ----- now playing (Windows media sessions; our own remote session is skipped) -----
    private Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager? _media;

    private async void InitNowPlaying()
    {
        try
        {
            _media = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _media.SessionsChanged += (_, _) => Dispatcher.BeginInvoke(new Action(RefreshNowPlaying));
            _media.CurrentSessionChanged += (_, _) => Dispatcher.BeginInvoke(new Action(RefreshNowPlaying));
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            t.Tick += (_, _) => { if (IsVisible) RefreshNowPlaying(); };
            t.Start();
            RefreshNowPlaying();
        }
        catch (Exception ex) { Log.Info($"Now playing unavailable: {ex.Message}"); }
    }

    private Windows.Media.Control.GlobalSystemMediaTransportControlsSession? MusicSession()
    {
        if (_media == null) return null;
        bool Ours(Windows.Media.Control.GlobalSystemMediaTransportControlsSession s) =>
            s.SourceAppUserModelId.Contains("NothingBuds", StringComparison.OrdinalIgnoreCase);
        var cur = _media.GetCurrentSession();
        if (cur != null && !Ours(cur)) return cur;
        return _media.GetSessions().FirstOrDefault(s => !Ours(s));
    }

    private async void RefreshNowPlaying()
    {
        try
        {
            var s = MusicSession();
            if (s == null)
            {
                NowTitle.Text = "Nothing playing";
                NowArtist.Text = "Start music in any app";
                NowApp.Text = "";
                NowPlayGlyph.Text = "\uE768";
                return;
            }
            var props = await s.TryGetMediaPropertiesAsync();
            var playing = s.GetPlaybackInfo().PlaybackStatus ==
                          Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            NowTitle.Text = string.IsNullOrWhiteSpace(props.Title) ? "Unknown track" : props.Title;
            NowArtist.Text = string.IsNullOrWhiteSpace(props.Artist) ? "—" : props.Artist;
            string app = s.SourceAppUserModelId;
            app = System.IO.Path.GetFileNameWithoutExtension(app.Split('!')[0]);
            NowApp.Text = playing ? $"Playing in {app}" : $"Paused in {app}";
            NowPlayGlyph.Text = playing ? "\uE769" : "\uE768";
        }
        catch { }
    }

    private async void NowPrev_Click(object sender, RoutedEventArgs e)
    { var s = MusicSession(); if (s != null) await s.TrySkipPreviousAsync(); RefreshNowPlaying(); }
    private async void NowNext_Click(object sender, RoutedEventArgs e)
    { var s = MusicSession(); if (s != null) await s.TrySkipNextAsync(); RefreshNowPlaying(); }
    private async void NowPlay_Click(object sender, RoutedEventArgs e)
    { var s = MusicSession(); if (s != null) await s.TryTogglePlayPauseAsync(); RefreshNowPlaying(); }

    /// <summary>"Running for you": the automations that are on, as plain words.</summary>
    private void SyncAutoStatus()
    {
        var s = AppSettings.Current;
        string On(bool b) => b ? "On" : "Off";
        AutoStatus.ItemsSource = new List<Tuple<string, string>>
        {
            Tuple.Create("Smart auto-ANC", On(s.SmartAnc)),
            Tuple.Create("PC remote", On(s.RemoteMode)),
            Tuple.Create("Sound follows the buds", On(s.AutoSwitchAudio)),
            Tuple.Create("Pause when taken off", On(s.PauseOnRemove)),
            Tuple.Create("Walk-away lock", On(s.WalkAwayLock)),
            Tuple.Create("Per-app profiles", s.AppProfiles.Count == 0 ? "None" : $"{s.AppProfiles.Count} app{(s.AppProfiles.Count == 1 ? "" : "s")}"),
        };
    }

    /// <summary>Radar rings: 0 lit = no signal, 5 = right here. Lit rings use the data red.</summary>
    private void PaintRadar(double? dbm)
    {
        int lit = dbm switch { null => 0, >= -50 => 5, >= -62 => 4, >= -72 => 3, >= -82 => 2, _ => 1 };
        var on = (System.Windows.Media.Brush)FindResource("RedBrush");
        var off = (System.Windows.Media.Brush)FindResource("Card2Brush");
        var rings = new System.Windows.Shapes.Ellipse[] { Ring5, Ring4, Ring3, Ring2 };
        for (int i = 0; i < rings.Length; i++) rings[i].Stroke = lit >= i + 1 ? on : off;
        Ring1.Fill = lit >= 5 ? on : off;
    }

    private static string AncSubtitle(AncMode m) => m switch
    {
        AncMode.Off => "Off",
        AncMode.Transparency => "Transparency",
        AncMode.Low => "On · Low",
        AncMode.Mid => "On · Mid",
        AncMode.High => "On · High",
        AncMode.Adaptive => "On · Adaptive",
        _ => m.ToString(),
    };

    private static bool IsNcFamily(AncMode m) =>
        m is AncMode.Low or AncMode.Mid or AncMode.High or AncMode.Adaptive;

    private void SetAnc(AncMode m)
    {
        AncNc.IsChecked = IsNcFamily(m);
        AncTr.IsChecked = m == AncMode.Transparency;
        AncOff.IsChecked = m == AncMode.Off;
        LvlLow.IsChecked = m == AncMode.Low;
        LvlMid.IsChecked = m == AncMode.Mid;
        LvlHigh.IsChecked = m == AncMode.High;
        LvlAdapt.IsChecked = m == AncMode.Adaptive;
        AncLevelRow.IsEnabled = IsNcFamily(m);
        AncLevelRow.Opacity = IsNcFamily(m) ? 1 : 0.35;
    }

    private async void AncMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        if (sender is not System.Windows.Controls.RadioButton rb) return;
        if (!rb.IsChecked.GetValueOrDefault()) return;
        AncMode target = (rb.CommandParameter as string) switch
        {
            "TR" => AncMode.Transparency,
            "OFF" => AncMode.Off,
            // NC circle keeps current strength, defaulting to High
            _ => IsNcFamily(_devices.ActiveDevice.Anc) ? _devices.ActiveDevice.Anc : AncMode.High,
        };
        await _devices.ActiveDevice.SetAncAsync(target);
    }

    private async void AncLevel_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        if (sender is not System.Windows.Controls.RadioButton rb || rb.Tag is not string tag) return;
        if (!rb.IsChecked.GetValueOrDefault()) return;
        await _devices.ActiveDevice.SetAncAsync((AncMode)int.Parse(tag));
    }

    private void DeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // While the list is open, arrow-key highlight moves must not switch devices.
        if (_syncing || DeviceCombo.IsDropDownOpen) return;
        if (DeviceCombo.SelectedItem is EarDevice dev)
            _devices.SetActive(dev.Mac);
    }

    // Commit-on-close for the device dropdown: Esc (or no change) resyncs
    // the UI, anything else commits. Prevents highlight-walking from firing.
    private bool _comboEsc;
    private object? _devOpenItem;

    private void Combo_EscMark(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape) _comboEsc = true;
    }

    private void DeviceCombo_Opened(object sender, EventArgs e)
    {
        _devOpenItem = DeviceCombo.SelectedItem;
        _comboEsc = false;
    }

    private void DeviceCombo_Closed(object? sender, EventArgs e)
    {
        if (_syncing) { _comboEsc = false; return; }
        try
        {
            if (_comboEsc || Equals(DeviceCombo.SelectedItem, _devOpenItem))
            {
                _syncing = true;
                try { DeviceCombo.SelectedItem = _devices.ActiveDevice; }
                finally { _syncing = false; }
                return;
            }
            if (DeviceCombo.SelectedItem is EarDevice dev)
                _devices.SetActive(dev.Mac);
        }
        finally { _comboEsc = false; }
    }

    private async void PersonalAnc_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        await _devices.ActiveDevice.SetPersonalAncAsync(PersonalAncCheck.IsChecked.GetValueOrDefault());
    }

    // Track geometry: height 34 -> R = 17. The fill is inset R/3 on both ends
    // so its rounded ends stay concentric with the track's curves.
    private const double BassR = 17.0;

    private void PaintBass(int level, bool enabled)
    {
        level = Math.Clamp(level, 1, 5);
        double w = BassTrack.ActualWidth;
        double span = w - 2 * BassR / 3;
        BassFill.Width = w > 0 ? Math.Max(span * level / 5.0, 22) : 22;
        BassTrack.Opacity = enabled ? 1 : 0.35;
        PaintBassDots(w);
    }

    private readonly List<System.Windows.Shapes.Ellipse> _bassDots = new();

    /// <summary>Step dots at 40/60/80/100%, each shifted R left so fill
    /// edges never bisect them.</summary>
    private void PaintBassDots(double w)
    {
        if (_bassDots.Count == 0 && BassDots != null)
        {
            var muted = (System.Windows.Media.Brush)FindResource("MutedBrush");
            for (int i = 0; i < 4; i++)
            {
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 8, Height = 8, Fill = muted,
                };
                _bassDots.Add(dot);
                BassDots.Children.Add(dot);
            }
        }
        if (w <= 0) return;
        double[] fracs = { 0.4, 0.6, 0.8, 1.0 };
        double top = Math.Max((BassTrack.ActualHeight - 8) / 2, 0);
        for (int i = 0; i < _bassDots.Count && i < fracs.Length; i++)
        {
            System.Windows.Controls.Canvas.SetLeft(_bassDots[i], w * fracs[i] - BassR - 4);
            System.Windows.Controls.Canvas.SetTop(_bassDots[i], top);
        }
    }

    private void BassTrack_Resize(object sender, SizeChangedEventArgs e)
    {
        var d = _devices.ActiveDevice;
        if (d != null) PaintBass(d.BassLevel, d.BassEnabled);
    }

    private async void Bass_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        bool en = BassEnable.IsChecked.GetValueOrDefault();
        int lvl = _devices.ActiveDevice.BassLevel;
        await _devices.ActiveDevice.SetBassAsync(en, lvl);
        PaintBass(lvl, en);
        BassSub.Text = en ? $"On · Level {lvl}" : "Off";
    }

    private bool _bassDrag;
    private System.Threading.CancellationTokenSource? _bassCts;

    private void BassTrack_Press(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _bassDrag = true;
        BassTrack.CaptureMouse();
        BassTrack_Set(e);
        e.Handled = true;
    }

    private void BassTrack_Move(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_bassDrag) BassTrack_Set(e);
    }

    private void BassTrack_Release(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _bassDrag = false;
        BassTrack.ReleaseMouseCapture();
    }

    private void BassTrack_Set(System.Windows.Input.MouseEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        double w = Math.Max(BassTrack.ActualWidth, 1);
        double x = e.GetPosition(BassTrack).X;
        double frac = (x - BassR / 3) / (w - 2 * BassR / 3);
        frac = Math.Clamp(frac, 0, 1);
        // Dots sit on level boundaries; a dot tap belongs to its level.
        // Epsilon counters FP noise (0.4*5 can read 2.0000000004 -> ceiling 3).
        int lvl = Math.Clamp((int)Math.Ceiling(frac * 5 - 1e-9), 1, 5);
        Services.Log.Info($"Bass tap x={x:F1} w={w:F1} frac={frac:F3} -> lvl={lvl}");
        bool en = BassEnable.IsChecked.GetValueOrDefault();
        PaintBass(lvl, en);
        BassSub.Text = en ? $"On · Level {lvl}" : "Off";
        _bassCts?.Cancel();
        var cts = _bassCts = new System.Threading.CancellationTokenSource();
        var dev = _devices.ActiveDevice;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, cts.Token);
                await dev.SetBassAsync(en, lvl);
            }
            catch (TaskCanceledException) { }
        });
    }

    private async void InEar_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        await _devices.ActiveDevice.SetInEarAsync(InEarCheck.IsChecked.GetValueOrDefault());
    }

    private async void Latency_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        bool on = LatencyCheck.IsChecked.GetValueOrDefault();
        await _devices.ActiveDevice.SetLatencyAsync(on);
        _devices.RememberLatency(_devices.ActiveDevice.Mac, on);
    }

    private void AutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        AutoStart.SetEnabled(AutoStartCheck.IsChecked.GetValueOrDefault());
    }

    private async void RingL_Click(object sender, RoutedEventArgs e)
    {
        var dev = _devices.ActiveDevice;
        if (dev == null) return;
        // Toggle this side, like the web/mobile app (Stop silences both).
        await dev.RingAsync(left: true, on: !dev.RingingLeft);
    }
    private async void RingR_Click(object sender, RoutedEventArgs e)
    {
        var dev = _devices.ActiveDevice;
        if (dev == null) return;
        await dev.RingAsync(left: false, on: !dev.RingingRight);
    }
    private async void RingStop_Click(object sender, RoutedEventArgs e)
    {
        if (_devices.ActiveDevice != null) await _devices.ActiveDevice.RingStopAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) =>
        await _devices.RefreshActiveAsync();

    // F5 always refreshes now; foreground activation refreshes at most
    // every 5s so alt-tabbing doesn't spam the buds with GET bursts.
    private DateTime _lastFgRefresh = DateTime.MinValue;

    private async void RefreshIfStale()
    {
        if ((DateTime.UtcNow - _lastFgRefresh).TotalSeconds < 5) return;
        _lastFgRefresh = DateTime.UtcNow;
        await _devices.RefreshActiveAsync();
    }

    private async void Window_PreviewKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.F5)
        {
            e.Handled = true;
            _lastFgRefresh = DateTime.UtcNow;
            await _devices.RefreshActiveAsync();
        }
    }

    private async void AddDevice_Click(object sender, RoutedEventArgs e)
    {
        AddDeviceButton.IsEnabled = false;
        ScanStatus.Text = "Scanning paired Bluetooth devices…";
        try
        {
            _lastScan = await _devices.ScanForNothingDevicesAsync(s => ScanStatus.Text = s);
            if (_lastScan.Count == 0)
            {
                ScanStatus.Text = "No Nothing/CMF buds found. Pair them in Windows Bluetooth settings first (case open, setup button 2s), then scan again.";
                ScanResults.Visibility = Visibility.Collapsed;
            }
            else
            {
                ScanStatus.Text = $"Found {_lastScan.Count}: double-click to remember + connect.";
                ScanResults.ItemsSource = _lastScan.Select(s => $"{s.Name}  ({s.Mac})").ToList();
                ScanResults.Visibility = Visibility.Visible;
            }
        }
        finally { AddDeviceButton.IsEnabled = true; }
    }

    private async void ScanResults_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        int i = ScanResults.SelectedIndex;
        if (i < 0 || i >= _lastScan.Count) return;
        var pick = _lastScan[i];
        ScanStatus.Text = $"Connecting to {pick.Name}…";
        var dev = await _devices.AddAndConnectAsync(pick);
        ScanStatus.Text = dev != null ? $"Added {pick.Name} — will auto-connect next launch." : "Connect failed.";
        ScanResults.Visibility = Visibility.Collapsed;
    }

    private void RemoveDevice_Click(object sender, RoutedEventArgs e)
    {
        int i = RememberedList.SelectedIndex;
        if (i < 0) return;
        var all = _devices.Remembered.ToList();
        if (i < all.Count) _devices.Forget(all[i].Mac);
    }

    // ----- touch controls -----
    private readonly Dictionary<(byte side, byte control, byte gesture), ComboBox> _gestureCombos = new();
    private GestureFamily? _gestureFamily;

    private void BuildGestureGrid() { } // built per model in SyncGestures

    /// <summary>Rows = the model's gestures; columns = Left/Right buds, or one column for
    /// one-body devices (headphones, neckband).</summary>
    private void BuildGestureGridFor(GestureFamily fam)
    {
        GestureGrid.Children.Clear();
        GestureGrid.RowDefinitions.Clear();
        _gestureCombos.Clear();
        GestureGrid.ColumnDefinitions[2].Width = fam.SingleBody ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        void Header(string text, int col)
        {
            var t = new TextBlock { Text = text, Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"),
                                    FontSize = 12, Margin = new Thickness(4, 0, 4, 4) };
            Grid.SetRow(t, 0); Grid.SetColumn(t, col);
            GestureGrid.Children.Add(t);
        }
        GestureGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (fam.SingleBody) Header("Control", 1);
        else { Header("Left", 1); Header("Right", 2); }
        int row = 1;
        var sides = fam.SingleBody ? new[] { (Gestures.Body, 1) } : new[] { (Gestures.Left, 1), (Gestures.Right, 2) };
        foreach (var kind in fam.Kinds)
        {
            GestureGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = kind.Label, VerticalAlignment = VerticalAlignment.Center,
                                        Margin = new Thickness(0, 0, 12, 6) };
            Grid.SetRow(label, row); Grid.SetColumn(label, 0);
            GestureGrid.Children.Add(label);
            foreach (var (side, col) in sides)
            {
                var cb = new ComboBox { ItemsSource = kind.Actions, Margin = new Thickness(4, 0, 4, 6),
                                        Tag = (side, kind) };
                cb.SelectionChanged += Gesture_Changed;
                Grid.SetRow(cb, row); Grid.SetColumn(cb, col);
                GestureGrid.Children.Add(cb);
                _gestureCombos[(side, kind.Control, kind.Code)] = cb;
            }
            row++;
        }
    }

    private void SyncGestures(EarDevice d)
    {
        GestureCard.Visibility = d.GesturesSupported ? Visibility.Visible : Visibility.Collapsed;
        GestureNone.Visibility = d.GesturesSupported ? Visibility.Collapsed : Visibility.Visible;
        GestureNone.Text = d.GestureFamily == null
            ? $"Touch controls for the {d.Profile.MarketingName} aren't mapped yet."
            : "Reading the controls from the buds…";
        if (!d.GesturesSupported) return;
        var fam = d.GestureFamily!;
        if (!ReferenceEquals(fam, _gestureFamily)) { BuildGestureGridFor(fam); _gestureFamily = fam; }
        foreach (var ((side, control, gesture), cb) in _gestureCombos)
            {
                var kind = (GestureKind)((ValueTuple<byte, GestureKind>)cb.Tag).Item2;
                if (d.GestureMap.TryGetValue((side, control, gesture), out byte code))
                {
                    cb.IsEnabled = true;
                    var opt = kind.Actions.FirstOrDefault(a => a.Code == code);
                    if (!Equals(cb.SelectedItem, opt)) cb.SelectedItem = opt;
                }
                else cb.IsEnabled = false; // buds don't offer this gesture on this side
            }
    }

    private async void Gesture_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || sender is not ComboBox cb || cb.SelectedItem is not GestureAction action) return;
        var dev = _devices.ActiveDevice;
        if (dev == null || cb.Tag is not ValueTuple<byte, GestureKind> tag) return;
        var (side, kind) = tag;
        if (dev.GestureMap.TryGetValue((side, kind.Control, kind.Code), out byte cur) && cur == action.Code) return;
        Log.Info($"Gesture {(side == Gestures.Left ? "L" : side == Gestures.Right ? "R" : "body")} {kind.Label} -> {action.Label}");
        await dev.SetGestureAsync(side, kind.Control, kind.Code, action.Code);
    }

    // ----- app settings -----
    private void AppSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        var s = AppSettings.Current;
        s.TrayBattery = TrayBatteryCheck.IsChecked == true;
        s.LowBatteryAlert = LowBatteryCheck.IsChecked == true;
        s.AncHotkey = AncHotkeyCheck.IsChecked == true;
        s.AutoSwitchAudio = AutoAudioCheck.IsChecked == true;
        s.WalkAwayLock = WalkAwayCheck.IsChecked == true;
        s.SmartAnc = SmartAncCheck.IsChecked == true;
        s.RemoteMode = RemoteCheck.IsChecked == true;
        s.GameMode = GameModeCheck.IsChecked == true;
        s.PauseOnRemove = PauseRemoveCheck.IsChecked == true;
        s.Overlay = OverlayCheck.IsChecked == true;
        s.Widget = WidgetCheck.IsChecked == true;
        s.HearingGuard = HearingCheck.IsChecked == true;
        s.WeeklyReport = ReportCheck.IsChecked == true;
        s.Save();
    }

    // ----- per-app sound profiles -----
    private static ComboBoxItem Item(string label, object? tag) => new() { Content = label, Tag = tag };

    private void InitProfileEditors()
    {
        ProfileAnc.ItemsSource = new[] { Item("Don't change", null), Item("Noise cancelling", "NC"),
                                         Item("Transparency", "Transparency"), Item("Off", "Off") };
        ProfileLatency.ItemsSource = new[] { Item("Don't change", null), Item("On", true), Item("Off", false) };
        ProfileAnc.SelectedIndex = ProfileLatency.SelectedIndex = 0;
        FillProfileEq(null);
        ProfileEq.DropDownOpened += (_, _) => FillProfileEq((ProfileEq.SelectedItem as ComboBoxItem)?.Tag as int?);
        RefreshProfileList();
    }

    private void FillProfileEq(int? select)
    {
        var items = new List<ComboBoxItem> { Item("Don't change", null) };
        var opts = _devices.ActiveDevice?.EqOptions;
        if (opts != null) items.AddRange(opts.Select(o => Item(o.Label, o.Value)));
        ProfileEq.ItemsSource = items;
        ProfileEq.SelectedItem = items.FirstOrDefault(i => Equals(i.Tag, select)) ?? items[0];
    }

    private void ProfileApp_Opened(object? sender, EventArgs e)
    {
        string? keep = ProfileApp.SelectedItem as string;
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                if (p.MainWindowHandle != IntPtr.Zero && p.ProcessName != "NothingBuds")
                    names.Add(p.ProcessName);
            }
            catch { }
            finally { p.Dispose(); }
        }
        if (keep != null) names.Add(keep);
        ProfileApp.ItemsSource = names.ToList();
        ProfileApp.SelectedItem = keep;
    }

    private void RefreshProfileList()
    {
        ProfileList.ItemsSource = null;
        ProfileList.ItemsSource = AppSettings.Current.AppProfiles.ToList();
        ProfileEmpty.Visibility = AppSettings.Current.AppProfiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ProfileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfileList.SelectedItem is not AppProfileRule r) return;
        ProfileApp.ItemsSource = new List<string> { r.Process };
        ProfileApp.SelectedItem = r.Process;
        ProfileAnc.SelectedItem = ((IEnumerable<ComboBoxItem>)ProfileAnc.ItemsSource).First(i => Equals(i.Tag, r.Anc));
        ProfileLatency.SelectedItem = ((IEnumerable<ComboBoxItem>)ProfileLatency.ItemsSource).First(i => Equals(i.Tag, r.Latency));
        FillProfileEq(r.Eq);
        if (r.Eq != null && (ProfileEq.SelectedItem as ComboBoxItem)?.Tag == null)
        {
            // Device not connected: keep the saved EQ visible so saving doesn't drop it.
            var items = (List<ComboBoxItem>)ProfileEq.ItemsSource;
            var saved = Item(r.EqLabel ?? $"Preset {r.Eq}", r.Eq);
            items.Add(saved);
            ProfileEq.ItemsSource = null; ProfileEq.ItemsSource = items;
            ProfileEq.SelectedItem = saved;
        }
        ProfileStatus.Text = "";
    }

    private void ProfileSave_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileApp.SelectedItem is not string app)
        {
            ProfileStatus.Text = "Pick an app first. It has to be open to appear in the list.";
            return;
        }
        var eq = ProfileEq.SelectedItem as ComboBoxItem;
        var rule = new AppProfileRule
        {
            Process = app,
            Anc = (ProfileAnc.SelectedItem as ComboBoxItem)?.Tag as string,
            Eq = eq?.Tag as int?,
            EqLabel = eq?.Tag is int ? eq.Content as string : null,
            Latency = (ProfileLatency.SelectedItem as ComboBoxItem)?.Tag as bool?,
        };
        var list = AppSettings.Current.AppProfiles;
        int i = list.FindIndex(x => x.Process.Equals(app, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) list[i] = rule; else list.Add(rule);
        AppSettings.Current.Save();
        RefreshProfileList();
        ProfileStatus.Text = $"Saved. Takes effect next time {app} comes to the front.";
    }

    private void ProfileRemove_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileList.SelectedItem is not AppProfileRule r) { ProfileStatus.Text = "Select a profile to remove."; return; }
        AppSettings.Current.AppProfiles.Remove(r);
        AppSettings.Current.Save();
        RefreshProfileList();
        ProfileStatus.Text = $"Removed {r.Process}.";
    }

    // ----- smart auto-ANC, PC remote, radar -----
    private static App TheApp => (App)System.Windows.Application.Current;
    private System.Windows.Threading.DispatcherTimer? _radarTimer;

    private void InitSmartFeatures()
    {
        SyncSettingChecks();
        AppSettings.Changed += () => Dispatcher.BeginInvoke(SyncSettingChecks);

        TheApp.SmartAnc.Level += (db, state) => Dispatcher.BeginInvoke(() =>
            SmartAncLevel.Text = $"Room noise {db:F0} dB · {state}" +
                                 (TheApp.SmartAnc.MicName != "" ? $"  ({TheApp.SmartAnc.MicName})" : ""));
        TheApp.SmartAnc.Status += s => Dispatcher.BeginInvoke(() => SmartAncLevel.Text = s);

        int row = 0;
        foreach (var sig in MediaRemote.Signals)
        {
            RemoteGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = sig.Label, VerticalAlignment = VerticalAlignment.Center,
                                        Margin = new Thickness(0, 0, 12, 6) };
            Grid.SetRow(label, row);
            RemoteGrid.Children.Add(label);
            var cb = new ComboBox { Margin = new Thickness(0, 0, 0, 6), Tag = sig.Vk.ToString(),
                                    ItemsSource = MediaRemote.Actions.Select(a => Item(a.Label, a.Key)).ToList() };
            string cur = AppSettings.Current.RemoteMap.TryGetValue(sig.Vk.ToString(), out var v) ? v : "Normal";
            cb.SelectedItem = ((List<ComboBoxItem>)cb.ItemsSource).First(i => (string)i.Tag! == cur);
            cb.SelectionChanged += (_, _) =>
            {
                if (cb.SelectedItem is ComboBoxItem it)
                {
                    AppSettings.Current.RemoteMap[(string)cb.Tag] = (string)it.Tag!;
                    AppSettings.Current.Save();
                }
            };
            Grid.SetRow(cb, row); Grid.SetColumn(cb, 1);
            RemoteGrid.Children.Add(cb);
            row++;
        }

        TheApp.Radar.Signal += dbm => Dispatcher.BeginInvoke(() =>
        {
            RadarText.Text = BudsRadar.Describe(dbm);
            PaintRadar(dbm);
            RadarSub.Text = $"Signal {dbm:F0} dBm · more rings = closer";
        });
    }

    /// <summary>Checkboxes follow settings (the tray menu can change them too).</summary>
    private void SyncSettingChecks()
    {
        var s = AppSettings.Current;
        bool was = _syncing;
        _syncing = true;
        try
        {
            TrayBatteryCheck.IsChecked = s.TrayBattery;
            LowBatteryCheck.IsChecked = s.LowBatteryAlert;
            AncHotkeyCheck.IsChecked = s.AncHotkey;
            AutoAudioCheck.IsChecked = s.AutoSwitchAudio;
            WalkAwayCheck.IsChecked = s.WalkAwayLock;
            SmartAncCheck.IsChecked = s.SmartAnc;
            RemoteCheck.IsChecked = s.RemoteMode;
            GameModeCheck.IsChecked = s.GameMode;
            PauseRemoveCheck.IsChecked = s.PauseOnRemove;
            OverlayCheck.IsChecked = s.Overlay;
            WidgetCheck.IsChecked = s.Widget;
            HearingCheck.IsChecked = s.HearingGuard;
            ReportCheck.IsChecked = s.WeeklyReport;
            SmartAncSlider.Value = s.SmartAncThreshold;
            SmartAncThrText.Text = $"{s.SmartAncThreshold:F0} dB";
            if (!s.SmartAnc) SmartAncLevel.Text = "Off";
            SyncAutoStatus();
        }
        finally { _syncing = was; }
    }

    private void SmartAncSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SmartAncThrText != null) SmartAncThrText.Text = $"{e.NewValue:F0} dB";
        if (_syncing || !IsLoaded) return;
        AppSettings.Current.SmartAncThreshold = e.NewValue;
        AppSettings.Current.Save();
    }

    private void Radar_Click(object sender, RoutedEventArgs e)
    {
        var radar = TheApp.Radar;
        if (radar.Running)
        {
            radar.Stop();
            _radarTimer?.Stop();
            RadarText.Text = "Off";
            RadarSub.Text = "Start it, then walk around.";
            PaintRadar(null);
            RadarButton.Content = "Start radar";
            return;
        }
        string? mac = _devices.ActiveDevice?.Mac ?? _devices.Remembered.FirstOrDefault()?.Mac;
        if (mac == null) return;
        try { radar.Start(mac); }
        catch (Exception ex)
        {
            RadarPanel.Visibility = Visibility.Visible;
            RadarText.Text = "Radar unavailable";
            RadarSub.Text = $"Bluetooth LE scanning failed: {ex.Message}";
            return;
        }
        RadarButton.Content = "Stop radar";
        RadarText.Text = "Searching…";
        RadarSub.Text = "Listening for your buds";
        PaintRadar(null);
        _radarTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _radarTimer.Tick -= RadarTimer_Tick;
        _radarTimer.Tick += RadarTimer_Tick;
        _radarTimer.Start();
    }

    private void RadarTimer_Tick(object? sender, EventArgs e)
    {
        var last = TheApp.Radar.LastSeen;
        if (last != DateTime.MinValue && DateTime.UtcNow - last < TimeSpan.FromSeconds(6)) return;
        RadarText.Text = "No signal";
        PaintRadar(null);
        RadarSub.Text = "Nothing heard for a few seconds. In the closed case, flat, or out of range: try another room.";
    }

    // ----- page switch from outside (notification clicks) -----
    public void ShowPage(string key)
    {
        switch (key)
        {
            case "Health": NavHealth.IsChecked = true; break;
            case "Sound": NavSound.IsChecked = true; break;
            case "Automation": NavAuto.IsChecked = true; break;
            default: NavOverview.IsChecked = true; break;
        }
    }

    // ----- scenes -----
    private void BuildScenes()
    {
        SceneGrid.Children.Clear();
        foreach (var sc in AppSettings.Current.Scenes)
        {
            var scene = sc;
            var content = new StackPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
            content.Children.Add(new TextBlock { Text = scene.Name, FontSize = 14, FontWeight = FontWeights.SemiBold });
            content.Children.Add(new TextBlock { Text = scene.Summary(), FontSize = 12, Margin = new Thickness(0, 3, 0, 0),
                                                 Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"),
                                                 TextWrapping = TextWrapping.Wrap });
            var btn = new System.Windows.Controls.Button
            {
                Style = (Style)FindResource("SceneButton"),
                Content = content,
                Margin = new Thickness(4),
            };
            btn.Click += async (_, _) =>
            {
                var d = _devices.ActiveDevice;
                if (d != null) await Scenes.ApplyAsync(d, scene, _devices);
            };
            SceneGrid.Children.Add(btn);
        }
    }

    // ----- dual connection -----
    private string _dualKey = "";

    private void SyncDual(EarDevice d)
    {
        DualCard.Visibility = d.DualEnabled.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (!d.DualEnabled.HasValue) return;
        DualCheck.IsChecked = d.DualEnabled;
        DualNote.Text = d.DualEnabled == true
            ? (d.DualDevices.Count == 0 ? "Looking for the devices these buds know…" : "Devices these buds know. Two can be connected at once.")
            : "Off: the buds connect to one device at a time.";
        string key = string.Join("|", d.DualDevices.Select(x => $"{x.Mac}{x.Connected}{x.IsSelf}")) + d.DualEnabled;
        if (key == _dualKey) return;
        _dualKey = key;
        DualList.Children.Clear();
        if (d.DualEnabled != true) return;
        foreach (var dev in d.DualDevices)
        {
            var row = new DockPanel { Height = 44 };
            if (!dev.IsSelf)
            {
                var b = new System.Windows.Controls.Button
                {
                    Content = dev.Connected ? "Disconnect" : "Connect",
                    Style = (Style)FindResource("SecondaryButton"),
                    MinHeight = 30, Padding = new Thickness(14, 0, 14, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var target = dev;
                b.Click += async (_, _) =>
                {
                    var a = _devices.ActiveDevice;
                    if (a != null) await a.DualConnectAsync(target.Mac, !target.Connected);
                };
                DockPanel.SetDock(b, Dock.Right);
                row.Children.Add(b);
            }
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = dev.IsSelf ? $"{dev.Name} (this PC)" : dev.Name, FontSize = 13 });
            text.Children.Add(new TextBlock { Text = dev.Connected ? "Connected" : "Not connected", Style = (Style)FindResource("Meta") });
            row.Children.Add(text);
            DualList.Children.Add(row);
        }
    }

    private async void Dual_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing || _devices.ActiveDevice == null) return;
        await _devices.ActiveDevice.SetDualAsync(DualCheck.IsChecked == true);
    }

    // ----- health & stats -----
    private System.Windows.Threading.DispatcherTimer? _healthTimer;

    private void StartHealthRefresh()
    {
        RefreshHealth();
        if (_healthTimer != null) return;
        _healthTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _healthTimer.Tick += (_, _) => { if (IsVisible && PageHealth.Visibility == Visibility.Visible) RefreshHealth(); };
        _healthTimer.Start();
    }

    private System.Windows.Media.Brush B(string key) => (System.Windows.Media.Brush)FindResource(key);

    private TextBlock FigureText(string text) =>
        new() { Text = text, Style = (Style)FindResource("Figure") };
    private TextBlock MetaText(string text, double top = 0) =>
        new() { Text = text, Style = (Style)FindResource("Meta"), Margin = new Thickness(0, top, 0, 0) };
    private TextBlock SectionText(string text) =>
        new() { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 8) };

    private UIElement KeyValue(string label, string value)
    {
        var dp = new DockPanel { Height = 26 };
        var v = new TextBlock { Text = value, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(v, Dock.Right);
        dp.Children.Add(v);
        dp.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = B("MutedBrush"), VerticalAlignment = VerticalAlignment.Center });
        return dp;
    }

    /// <summary>A labelled row with a thin proportional bar under it (one hue, grey track).</summary>
    private UIElement BarRow(string label, string value, double frac, bool alert = false)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        sp.Children.Add(KeyValue(label, value));
        sp.Children.Add(new System.Windows.Controls.ProgressBar
        {
            Minimum = 0, Maximum = 1, Value = Math.Clamp(frac, 0, 1), Height = 4,
            Foreground = alert ? B("RedBrush") : System.Windows.Media.Brushes.White,
        });
        return sp;
    }

    /// <summary>Seven columns with day labels; values scaled to max. Bars over the limit go red.</summary>
    private UIElement Columns(IList<double> values, IList<string> labels, double max, double? limit = null)
    {
        var g = new System.Windows.Controls.Grid { Height = 96, Margin = new Thickness(0, 4, 0, 0) };
        g.RowDefinitions.Add(new RowDefinition());
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < values.Count; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition());
            double h = max > 0 ? Math.Max(values[i] / max * 70, values[i] > 0 ? 2 : 0) : 0;
            var bar = new System.Windows.Controls.Border
            {
                Height = h, Width = 14, CornerRadius = new CornerRadius(2, 2, 0, 0),
                Background = limit is double lim && values[i] >= lim ? B("RedBrush") : System.Windows.Media.Brushes.White,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            var track = new System.Windows.Controls.Border { Width = 14, Height = 1, Background = B("ActiveBrush"),
                                                             VerticalAlignment = VerticalAlignment.Bottom };
            System.Windows.Controls.Grid.SetColumn(track, i);
            System.Windows.Controls.Grid.SetColumn(bar, i);
            g.Children.Add(track);
            g.Children.Add(bar);
            var lbl = new TextBlock { Text = labels[i], Style = (Style)FindResource("Meta"), HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                                      Margin = new Thickness(0, 6, 0, 0) };
            System.Windows.Controls.Grid.SetColumn(lbl, i);
            System.Windows.Controls.Grid.SetRow(lbl, 1);
            g.Children.Add(lbl);
        }
        return g;
    }

    private void RefreshHealth()
    {
        var usage = TheApp.Usage;
        var s = usage.Snapshot();
        var now = DateTime.Now;
        string todayKey = now.ToString("yyyy-MM-dd");
        DayStats Day(DateTime t) => s.Days.FirstOrDefault(x => x.Date == t.ToString("yyyy-MM-dd")) ?? new DayStats();
        var last7 = Enumerable.Range(0, 7).Select(i => now.Date.AddDays(i - 6)).ToList();
        string Dl(DateTime t) => t.ToString("ddd")[..2];

        // --- hearing guard ---
        double dose = usage.WeekDose();
        HearingBody.Children.Clear();
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(FigureText($"{dose * 100:F0}%"));
        HearingBody.Children.Add(top);
        HearingBody.Children.Add(MetaText("of the safe listening for the last 7 days"));
        HearingBody.Children.Add(new System.Windows.Controls.ProgressBar
        {
            Minimum = 0, Maximum = 1, Value = Math.Min(dose, 1), Height = 6, Margin = new Thickness(0, 10, 0, 0),
            Foreground = dose >= 0.8 ? B("RedBrush") : System.Windows.Media.Brushes.White,
        });
        var today = Day(now);
        HearingBody.Children.Add(SectionText("Today"));
        HearingBody.Children.Add(KeyValue("Listening", Insights.Hours(today.ListenSec)));
        HearingBody.Children.Add(KeyValue("Average level", today.ListenSec > 0 ? $"about {today.AvgDb:F0} dB" : "—"));
        HearingBody.Children.Add(KeyValue("Right now", usage.NowDb is double nd ? $"about {nd:F0} dB" : "Silent"));
        HearingBody.Children.Add(SectionText("Daily share of the weekly limit"));
        HearingBody.Children.Add(Columns(last7.Select(t => Day(t).Dose * 100).ToList(), last7.Select(Dl).ToList(),
                                         Math.Max(20, last7.Max(t => Day(t).Dose * 100)), limit: 100.0 / 7 * 1.5));
        HearingBody.Children.Add(MetaText("Estimated from the volume and what's playing, assuming about 100 dB at full volume. WHO guideline: 80 dB for 40 hours a week; every +3 dB halves the safe time.", 10));

        // --- this week ---
        var ws = Insights.WeekStart(now);
        var weekDays = Enumerable.Range(0, 7).Select(i => ws.AddDays(i)).ToList();
        double weekSec = weekDays.Sum(t => Day(t).ListenSec);
        double lastWeekSec = Enumerable.Range(0, 7).Sum(i => Day(ws.AddDays(i - 7)).ListenSec);
        ReportBody.Children.Clear();
        ReportBody.Children.Add(FigureText(Insights.Hours(weekSec)));
        ReportBody.Children.Add(MetaText(lastWeekSec > 0 ? $"listened since Monday · {Insights.Hours(lastWeekSec)} last week"
                                                         : "listened since Monday · no data for last week"));
        ReportBody.Children.Add(Columns(weekDays.Select(t => Day(t).ListenSec / 3600).ToList(), weekDays.Select(Dl).ToList(),
                                        Math.Max(1, weekDays.Max(t => Day(t).ListenSec / 3600))));
        ReportBody.Children.Add(SectionText("Top apps"));
        var apps = weekDays.SelectMany(t => Day(t).AppSec).GroupBy(kv => kv.Key)
                           .Select(g => (name: g.Key, sec: g.Sum(kv => kv.Value))).OrderByDescending(x => x.sec).Take(4).ToList();
        if (apps.Count == 0) ReportBody.Children.Add(MetaText("Nothing played through the buds yet this week."));
        foreach (var (name, sec) in apps)
            ReportBody.Children.Add(BarRow(name, Insights.Hours(sec), sec / apps[0].sec));
        ReportBody.Children.Add(SectionText("Noise control while listening"));
        var anc = weekDays.SelectMany(t => Day(t).AncSec).GroupBy(kv => kv.Key)
                          .ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value));
        double ancTotal = anc.Values.Sum();
        if (ancTotal == 0) ReportBody.Children.Add(MetaText("—"));
        foreach (var mode in new[] { "ANC", "Transparency", "Off", "No ANC" }.Where(anc.ContainsKey))
            ReportBody.Children.Add(BarRow(mode, $"{anc[mode] / ancTotal * 100:F0}%", anc[mode] / ancTotal));

        // --- battery health ---
        BatteryBody.Children.Clear();
        var (cl, cr) = Insights.Cycles(s.Battery);
        var cyc = new StackPanel { Orientation = Orientation.Horizontal };
        cyc.Children.Add(FigureText($"{(cl + cr) / 2:F1}"));
        BatteryBody.Children.Add(cyc);
        BatteryBody.Children.Add(MetaText($"charge cycles since {s.Since:d MMM} · left {cl:F1}, right {cr:F1}"));
        BatteryBody.Children.Add(SectionText("Battery used per hour of listening"));
        var weeks = Enumerable.Range(0, 6).Select(i => ws.AddDays(-7 * (5 - i))).ToList();
        var drains = weeks.Select(w => (w, rate: Insights.DrainPerHour(s, w))).ToList();
        var known = drains.Where(x => x.rate.HasValue).ToList();
        if (known.Count == 0)
            BatteryBody.Children.Add(MetaText("Needs at least an hour of listening and a 5% drop in a week. Check back after a few days."));
        double maxRate = known.Count > 0 ? known.Max(x => x.rate!.Value) : 1;
        foreach (var (w, rate) in drains.Where(x => x.rate.HasValue))
            BatteryBody.Children.Add(BarRow(w == ws ? "This week" : $"Week of {w:d MMM}", $"{rate:F1}% / h", rate!.Value / maxRate));
        if (known.Count >= 2)
        {
            double first = known.First().rate!.Value, latest = known.Last().rate!.Value;
            double change = (latest - first) / first * 100;
            BatteryBody.Children.Add(MetaText(Math.Abs(change) < 10
                ? "Draining about the same as when tracking began."
                : change > 0 ? $"Draining {change:F0}% faster than when tracking began. Worth noting for a warranty claim if it keeps rising."
                             : $"Draining {-change:F0}% slower than when tracking began.", 6));
        }
        var lastSample = s.Battery.LastOrDefault();
        BatteryBody.Children.Add(SectionText("Last reading"));
        BatteryBody.Children.Add(KeyValue("Left", lastSample?.L is int l ? $"{l}%{(lastSample.ChgL ? " · charging" : "")}" : "—"));
        BatteryBody.Children.Add(KeyValue("Right", lastSample?.R is int r ? $"{r}%{(lastSample.ChgR ? " · charging" : "")}" : "—"));
        BatteryBody.Children.Add(KeyValue("Recorded", lastSample != null ? lastSample.T.ToString("ddd HH:mm") : "—"));
    }
}
