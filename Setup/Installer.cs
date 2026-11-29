// What the setup actually does. Per-user, no admin:
//   %LocalAppData%\Programs\NothingBuds          app files (+ "Uninstall NothingBuds.exe")
//   Start menu shortcut, optional desktop shortcut
//   HKCU Run "NothingBuds" (start with Windows), the same value the app's own switch writes
//   HKCU ...\Uninstall\NothingBuds                the "Installed apps" entry
// Settings, stats and logs in %AppData%\NothingBuds are kept unless asked.

using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;

namespace NothingBudsSetup;

public sealed record SetupOptions(bool Autostart, bool Desktop, bool RemoveData = false);

public static class Installer
{
    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "NothingBuds");
    public static string AppExe => Path.Combine(Dir, "NothingBuds.exe");
    private static string UninstallerExe => Path.Combine(Dir, "Uninstall NothingBuds.exe");
    private static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NothingBuds");
    private static readonly string StartMenuLink = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), "NothingBuds.lnk");
    private static readonly string DesktopLink = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "NothingBuds.lnk");
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NothingBuds";
    // The earlier Inno Setup build registered itself under this id.
    private const string OldInnoKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6B0F6E3C-2C5A-4B7E-9C3E-5A1B0D0E0B01}_is1";

    public static string Version =>
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";

    public static bool IsInstalled => File.Exists(AppExe);

    public static void Install(SetupOptions o, Action<int, string> progress)
    {
        progress(5, "Closing NothingBuds if it's running");
        StopApp();

        progress(12, "Tidying up the previous version");
        RemoveOldInno();
        if (Directory.Exists(Dir))
            foreach (var f in Directory.GetFiles(Dir, "*", SearchOption.AllDirectories))
                try { File.Delete(f); } catch { /* in use: overwritten below */ }

        progress(20, "Copying files");
        using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
                             ?? throw new InvalidOperationException("This setup was built without the app inside."))
        using (var zip = new ZipArchive(payload, ZipArchiveMode.Read))
        {
            Directory.CreateDirectory(Dir);
            int n = zip.Entries.Count, i = 0;
            foreach (var e in zip.Entries)
            {
                string dest = Path.GetFullPath(Path.Combine(Dir, e.FullName));
                if (!dest.StartsWith(Dir, StringComparison.OrdinalIgnoreCase)) continue; // no path escapes
                if (string.IsNullOrEmpty(e.Name)) { Directory.CreateDirectory(dest); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                e.ExtractToFile(dest, overwrite: true);
                progress(20 + 60 * ++i / Math.Max(n, 1), $"Copying files  {i} of {n}");
            }
        }

        progress(84, "Adding the uninstaller");
        // Prefer the small uninstaller packed inside; fall back to a copy of this setup.
        using (var un = Assembly.GetExecutingAssembly().GetManifestResourceStream("uninstaller.exe"))
        {
            if (un != null)
            {
                using var fs = File.Create(UninstallerExe);
                un.CopyTo(fs);
            }
            else
            {
                string self = Environment.ProcessPath!;
                if (!string.Equals(self, UninstallerExe, StringComparison.OrdinalIgnoreCase))
                    File.Copy(self, UninstallerExe, overwrite: true);
            }
        }

        progress(88, "Creating shortcuts");
        Shortcut(StartMenuLink, AppExe);
        if (o.Desktop) Shortcut(DesktopLink, AppExe);
        else TryDelete(DesktopLink);

        progress(93, "Registering with Windows");
        using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (o.Autostart) run.SetValue("NothingBuds", $"\"{AppExe}\" --minimized");
            else if (run.GetValue("NothingBuds") != null) run.DeleteValue("NothingBuds");
        }
        using (var u = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            u.SetValue("DisplayName", "NothingBuds");
            u.SetValue("DisplayVersion", Version);
            u.SetValue("Publisher", "NothingBuds (unofficial, community)");
            u.SetValue("DisplayIcon", AppExe);
            u.SetValue("InstallLocation", Dir);
            u.SetValue("UninstallString", $"\"{UninstallerExe}\" --uninstall");
            u.SetValue("QuietUninstallString", $"\"{UninstallerExe}\" --uninstall --silent");
            u.SetValue("NoModify", 1, RegistryValueKind.DWord);
            u.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            u.SetValue("EstimatedSize", (int)(DirSize(Dir) / 1024), RegistryValueKind.DWord);
        }
        progress(100, "Done");
    }

    public static void Uninstall(SetupOptions o, Action<int, string> progress)
    {
        progress(10, "Closing NothingBuds");
        StopApp();
        progress(35, "Removing shortcuts and start-up entry");
        TryDelete(StartMenuLink);
        TryDelete(DesktopLink);
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true))
            if (run?.GetValue("NothingBuds") != null) run.DeleteValue("NothingBuds");
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        RemoveOldInno();
        if (o.RemoveData)
        {
            progress(55, "Deleting your settings and stats");
            try { Directory.Delete(DataDir, recursive: true); } catch { }
        }
        progress(75, "Removing files");
        // This exe lives inside the folder it deletes: let a hidden cmd finish the job after we exit.
        Process.Start(new ProcessStartInfo("cmd.exe",
            $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{Dir}\"")
        { CreateNoWindow = true, UseShellExecute = false });
        progress(100, "Done");
    }

    private static void StopApp()
    {
        foreach (var p in Process.GetProcessesByName("NothingBuds"))
            try { p.Kill(); p.WaitForExit(4000); } catch { }
    }

    private static void RemoveOldInno()
    {
        Registry.CurrentUser.DeleteSubKeyTree(OldInnoKey, throwOnMissingSubKey: false);
        foreach (var f in new[] { "unins000.exe", "unins000.dat" }) TryDelete(Path.Combine(Dir, f));
        string oldGroup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "NothingBuds");
        try { if (Directory.Exists(oldGroup)) Directory.Delete(oldGroup, recursive: true); } catch { }
    }

    private static void Shortcut(string link, string target)
    {
        var t = Type.GetTypeFromProgID("WScript.Shell")!;
        dynamic shell = Activator.CreateInstance(t)!;
        dynamic s = shell.CreateShortcut(link);
        s.TargetPath = target;
        s.WorkingDirectory = Path.GetDirectoryName(target);
        s.Description = "NothingBuds - local companion for Nothing and CMF earbuds";
        s.IconLocation = target + ",0";
        s.Save();
    }

    private static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }

    private static long DirSize(string d) =>
        Directory.Exists(d) ? Directory.GetFiles(d, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;
}
