// Floating windows that live outside the dashboard:
//  - ChangeOverlay: a Nothing-style dot-matrix pop-up when the noise mode or
//    EQ changes while the dashboard isn't in front (a tap, the hotkey, smart
//    ANC, a profile). Never takes focus, clicks pass through, fades by itself.
//  - BudsWidget: a tiny always-on-top pill with L / R battery and the noise
//    mode. Drag it anywhere; double-click opens the dashboard.

using NothingBuds.Bluetooth;
using NothingBuds.Services;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Application = System.Windows.Application;
using Orientation = System.Windows.Controls.Orientation;

namespace NothingBuds;

internal static class FloatingWindow
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x80, WsExNoActivate = 0x08000000, WsExTransparent = 0x20;

    /// <summary>No taskbar/Alt-Tab entry, never steals focus; optionally click-through.</summary>
    public static void Apply(Window w, bool clickThrough)
    {
        var h = new WindowInteropHelper(w).Handle;
        int ex = GetWindowLong(h, GwlExStyle) | WsExToolWindow | WsExNoActivate;
        if (clickThrough) ex |= WsExTransparent;
        SetWindowLong(h, GwlExStyle, ex);
    }

    public static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    public static FontFamily Font(string key) => (FontFamily)Application.Current.FindResource(key);

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
}

public sealed class ChangeOverlay : Window
{
    private readonly TextBlock _big = new(), _small = new();
    private readonly System.Windows.Threading.DispatcherTimer _hold = new() { Interval = TimeSpan.FromSeconds(1.6) };

    public ChangeOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        Opacity = 0;

        _big.FontFamily = FloatingWindow.Font("NDot");
        _big.FontSize = 26;
        _big.Foreground = Brushes.White;
        _small.FontFamily = FloatingWindow.Font("Inter");
        _small.FontSize = 12;
        _small.Foreground = FloatingWindow.Res("FaintBrush");
        _small.Margin = new Thickness(0, 4, 0, 0);

        var dot = new Ellipse { Width = 9, Height = 9, Fill = FloatingWindow.Res("RedBrush"),
                                Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        var text = new StackPanel();
        text.Children.Add(_big);
        text.Children.Add(_small);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(dot);
        row.Children.Add(text);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11)),
            CornerRadius = new CornerRadius(26),
            Padding = new Thickness(26, 16, 30, 16),
            Child = row,
        };
        SourceInitialized += (_, _) => FloatingWindow.Apply(this, clickThrough: true);
        _hold.Tick += (_, _) => { _hold.Stop(); Fade(0, 260, hideAfter: true); };
    }

    /// <summary>Show e.g. ("ANC · HIGH", "CMF Buds 2a") near the bottom centre of the cursor's screen.</summary>
    public void Flash(string big, string small)
    {
        _big.Text = big;
        _small.Text = small;
        if (!IsVisible) Show();
        UpdateLayout();
        var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        var src = PresentationSource.FromVisual(this);
        double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1, sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        Left = area.Left / sx + (area.Width / sx - ActualWidth) / 2;
        Top = area.Top / sy + area.Height / sy * 0.80 - ActualHeight / 2;
        Fade(1, 140, hideAfter: false);
        _hold.Stop();
        _hold.Start();
    }

    private void Fade(double to, int ms, bool hideAfter)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms));
        if (hideAfter) a.Completed += (_, _) => { if (Opacity == 0) Hide(); };
        BeginAnimation(OpacityProperty, a);
    }
}

public sealed class BudsWidget : Window
{
    private readonly TextBlock _batt = new(), _mode = new();
    private readonly Ellipse _dot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 0, 10, 0),
                                            VerticalAlignment = VerticalAlignment.Center };

    public event Action? OpenRequested;

    public BudsWidget()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        Cursor = System.Windows.Input.Cursors.SizeAll;
        ToolTip = "Drag to move · double-click to open · right-click to hide";

        _batt.FontFamily = FloatingWindow.Font("NDot");
        _batt.FontSize = 15;
        _batt.Foreground = Brushes.White;
        _batt.VerticalAlignment = VerticalAlignment.Center;
        _mode.FontFamily = FloatingWindow.Font("Inter");
        _mode.FontSize = 12;
        _mode.Foreground = FloatingWindow.Res("MutedBrush");
        _mode.VerticalAlignment = VerticalAlignment.Center;

        var sep = new Border { Width = 1, Height = 16, Background = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)),
                               Margin = new Thickness(12, 0, 12, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_dot);
        row.Children.Add(_batt);
        row.Children.Add(sep);
        row.Children.Add(_mode);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x26)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(14, 9, 16, 9),
            Child = row,
        };

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { OpenRequested?.Invoke(); return; }
            try { DragMove(); } catch { }
            var s = AppSettings.Current;
            s.WidgetLeft = Left; s.WidgetTop = Top;
            s.Save();
        };
        MouseRightButtonUp += (_, _) =>
        {
            AppSettings.Current.Widget = false;
            AppSettings.Current.Save();
        };
        SourceInitialized += (_, _) => FloatingWindow.Apply(this, clickThrough: false);
        Loaded += (_, _) => PlaceInitially();
    }

    private void PlaceInitially()
    {
        var s = AppSettings.Current;
        var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                          SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (s.WidgetLeft is double l && s.WidgetTop is double t && vs.Contains(new Point(l + 20, t + 10)))
        {
            Left = l; Top = t;
            return;
        }
        // Default: bottom-right of the primary work area, above the tray.
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - ActualWidth - 24;
        Top = wa.Bottom - ActualHeight - 24;
    }

    public void Update(EarDevice? d)
    {
        bool live = d?.Connected == true;
        _dot.Fill = live ? FloatingWindow.Res("RedBrush") : FloatingWindow.Res("FaintBrush");
        if (!live || d == null)
        {
            _batt.Text = "--";
            _mode.Text = d == null ? "Not connected" : "Reconnecting";
            return;
        }
        string Pct(int? v) => v.HasValue ? $"{v}%" : "--";
        _batt.Text = $"L {Pct(d.BatteryLeft)}  R {Pct(d.BatteryRight)}";
        _mode.Text = !d.Profile.HasAnc ? d.Profile.MarketingName : d.Anc switch
        {
            AncMode.Transparency => "Transparency",
            AncMode.Off => "Noise control off",
            _ => $"ANC {d.Anc}",
        };
    }
}
