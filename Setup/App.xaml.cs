using System.IO;
using System.Windows;

namespace NothingBudsSetup;

/// <summary>NothingBuds-Setup.exe [--uninstall] [--silent] [--no-autostart] [--desktop] [--remove-data]</summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args.Select(a => a.ToLowerInvariant()).ToHashSet();
        // The uninstaller is this program under an "Uninstall" name, or with --uninstall.
        string exeName = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "");
        bool uninstall = args.Contains("--uninstall") || exeName.Contains("uninstall", StringComparison.OrdinalIgnoreCase);
        if (args.Contains("--silent"))
        {
            var o = new SetupOptions(!args.Contains("--no-autostart"), args.Contains("--desktop"), args.Contains("--remove-data"));
            int code = 0;
            try
            {
                if (uninstall) Installer.Uninstall(o, (_, _) => { });
                else Installer.Install(o, (_, _) => { });
            }
            catch { code = 1; }
            Shutdown(code);
            return;
        }
        new MainWindow(uninstall).Show();
    }
}
