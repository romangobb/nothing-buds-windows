using System.Diagnostics;
using System.Windows;
using System.Windows.Input;

namespace NothingBudsSetup;

public partial class MainWindow : Window
{
    private readonly bool _uninstall;
    private bool _busy;

    public MainWindow(bool uninstall)
    {
        _uninstall = uninstall;
        InitializeComponent();
        VersionText.Text = $"v{Installer.Version}";
        WhereText.Text = $"Installs for you only, no admin needed:\n{Installer.Dir}";
        if (uninstall)
        {
            ChooseTitle.Text = "Remove NothingBuds";
            ChooseBody.Text = "This removes the app, its shortcuts and its start-up entry. Your earbuds stay paired with Windows.";
            OptAutostart.Visibility = OptDesktop.Visibility = OptLaunch.Visibility = Visibility.Collapsed;
            OptRemoveData.Visibility = Visibility.Visible;
            GoButton.Content = "Uninstall";
            WhereText.Text = Installer.Dir;
            if (!Installer.IsInstalled)
            {
                ChooseTitle.Text = "NothingBuds isn't installed";
                ChooseBody.Text = "There's nothing to remove on this PC for your account.";
                OptRemoveData.Visibility = Visibility.Collapsed;
                GoButton.IsEnabled = false;
            }
        }
        else if (Installer.IsInstalled)
        {
            ChooseTitle.Text = "Update NothingBuds";
            ChooseBody.Text = "A copy is already installed. This replaces it with this version and keeps your settings.";
            GoButton.Content = "Update";
        }
    }

    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && !(e.OriginalSource is System.Windows.Controls.Button)) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) { if (!_busy) Close(); }

    private async void Go_Click(object sender, RoutedEventArgs e)
    {
        _busy = true;
        CloseButton.IsEnabled = false;
        StepChoose.Visibility = Visibility.Collapsed;
        StepWork.Visibility = Visibility.Visible;
        WorkTitle.Text = _uninstall ? "Removing" : "Installing";
        var o = new SetupOptions(OptAutostart.IsChecked == true, OptDesktop.IsChecked == true, OptRemoveData.IsChecked == true);
        var report = new Progress<(int pct, string step)>(p =>
        {
            Bar.Value = p.pct;
            WorkPct.Text = $"{p.pct}%";
            WorkStep.Text = p.step;
        });
        IProgress<(int, string)> r = report;
        try
        {
            await Task.Run(() =>
            {
                if (_uninstall) Installer.Uninstall(o, (pc, s) => r.Report((pc, s)));
                else Installer.Install(o, (pc, s) => r.Report((pc, s)));
            });
            await Task.Delay(350);
            ShowDone(ok: true);
            if (!_uninstall && OptLaunch.IsChecked == true) { Launch(); Close(); }
        }
        catch (Exception ex)
        {
            DoneBig.Text = "ERROR";
            DoneTitle.Text = _uninstall ? "Couldn't finish removing NothingBuds" : "Couldn't finish installing";
            DoneBody.Text = ex.Message;
            ShowDone(ok: false);
        }
        finally { _busy = false; CloseButton.IsEnabled = true; }
    }

    private void ShowDone(bool ok)
    {
        StepWork.Visibility = Visibility.Collapsed;
        StepDone.Visibility = Visibility.Visible;
        if (ok && _uninstall)
        {
            DoneBig.Text = "GONE";
            DoneTitle.Text = "NothingBuds is removed";
            DoneBody.Text = OptRemoveData.IsChecked == true
                ? "Everything is gone, including your settings and stats."
                : "Your settings and stats are kept in case you install it again.";
        }
        OpenButton.Visibility = ok && !_uninstall ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Open_Click(object sender, RoutedEventArgs e) { Launch(); Close(); }

    private static void Launch()
    {
        try { Process.Start(new ProcessStartInfo(Installer.AppExe) { UseShellExecute = true }); } catch { }
    }
}
