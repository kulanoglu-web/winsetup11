using FlottPC.Core.Infrastructure;
using FlottPC.Core.Startup;
using Microsoft.Win32;

namespace FlottPC.Core.RegistryCleanup;

public sealed class RegistryIssue
{
    public required string Category { get; init; }
    public required string Problem { get; init; }
    public required RegistryHive Hive { get; init; }
    public required RegistryView View { get; init; }

    /// <summary>Unterschlüssel relativ zum Hive, z. B. SOFTWARE\Microsoft\...</summary>
    public required string KeyPath { get; init; }

    /// <summary>null = ganzen Schlüssel löschen, sonst nur diesen Wert.</summary>
    public string? ValueName { get; init; }

    public string FullPath => $"{HiveName(Hive)}\\{KeyPath}" + (ValueName is null ? "" : $" → {ValueName}");

    internal static string HiveName(RegistryHive hive) => hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM";
}

public sealed record RegistryBackup(string Folder, DateTime Created, int Files)
{
    public string Title => $"Sicherung vom {Created:dd.MM.yyyy HH:mm}";
}

/// <summary>
/// Findet nur eindeutig verwaiste Einträge: Verweise auf Dateien/Ordner, die es auf
/// festen Laufwerken nicht mehr gibt. Vor jedem Löschen wird per „reg export“ gesichert.
/// Hinweis: Das macht Windows nicht spürbar schneller, räumt aber Reste deinstallierter Programme auf.
/// </summary>
public static class RegistryCleaner
{
    public static string BackupRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlottPC", "RegistryBackups");

    private static readonly (RegistryHive Hive, RegistryView View)[] Machine64And32 =
        [(RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32)];

    private static readonly (RegistryHive Hive, RegistryView View)[] AllLocations =
        [.. Machine64And32, (RegistryHive.CurrentUser, RegistryView.Registry64)];

    public static Task<List<RegistryIssue>> ScanAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var issues = new List<RegistryIssue>();
        Collect(issues, () => OrphanedUninstallEntries());
        Collect(issues, () => OrphanedAppPaths());
        Collect(issues, () => OrphanedRunEntries());
        Collect(issues, () => OrphanedSharedDlls());
        Collect(issues, () => OrphanedInstallerFolders());
        Collect(issues, () => OrphanedMuiCache());
        ct.ThrowIfCancellationRequested();
        return issues;
    }, ct);

    /// <summary>Sichert alle betroffenen Schlüssel und löscht dann die Einträge.</summary>
    public static async Task<(int Fixed, int Failed, string BackupFolder)> FixAsync(
        IReadOnlyList<RegistryIssue> issues, IProgress<string> progress, CancellationToken ct = default)
    {
        await RestorePoint.EnsureAsync("Registry bereinigt", progress);

        var folder = Path.Combine(BackupRoot, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
        Directory.CreateDirectory(folder);

        // 1) Sichern – pro Schlüssel eine .reg-Datei. Gelöscht wird nur, was gesichert ist.
        var backedUp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var group in issues.GroupBy(i => (i.Hive, i.View, i.KeyPath)))
        {
            ct.ThrowIfCancellationRequested();
            var (hive, view, keyPath) = group.Key;
            var file = Path.Combine(folder, $"{++index:D4}_{(view == RegistryView.Registry32 ? "32" : "64")}.reg");
            var (code, output) = await ProcessRunner.CaptureAsync(ProcessRunner.SystemExe("reg.exe"),
                $"export \"{RegistryIssue.HiveName(hive)}\\{keyPath}\" \"{file}\" /y /reg:{(view == RegistryView.Registry32 ? 32 : 64)}", ct: ct);
            if (code == 0) backedUp.Add($"{hive}|{view}|{keyPath}");
            else progress.Report($"⚠ Sicherung fehlgeschlagen, wird nicht gelöscht: {keyPath} ({output.Trim()})");
        }
        progress.Report($"Sicherung angelegt: {folder}");

        // 2) Löschen
        int ok = 0, failed = 0;
        foreach (var issue in issues)
        {
            if (!backedUp.Contains($"{issue.Hive}|{issue.View}|{issue.KeyPath}")) { failed++; continue; }
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(issue.Hive, issue.View);
                if (issue.ValueName is null)
                {
                    var parentPath = issue.KeyPath[..issue.KeyPath.LastIndexOf('\\')];
                    var name = issue.KeyPath[(issue.KeyPath.LastIndexOf('\\') + 1)..];
                    using var parent = baseKey.OpenSubKey(parentPath, writable: true);
                    parent?.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
                }
                else
                {
                    using var key = baseKey.OpenSubKey(issue.KeyPath, writable: true);
                    key?.DeleteValue(issue.ValueName, throwOnMissingValue: false);
                }
                ok++;
            }
            catch (Exception ex)
            {
                failed++;
                progress.Report($"⚠ {issue.FullPath}: {ex.Message}");
            }
        }

        Log.Info($"Registry: {ok} Einträge entfernt, {failed} übersprungen, Sicherung {folder}");
        return (ok, failed, folder);
    }

    public static List<RegistryBackup> GetBackups()
    {
        if (!Directory.Exists(BackupRoot)) return [];
        return Directory.EnumerateDirectories(BackupRoot)
            .Select(d => new RegistryBackup(d, Directory.GetCreationTime(d), Directory.GetFiles(d, "*.reg").Length))
            .Where(b => b.Files > 0)
            .OrderByDescending(b => b.Created)
            .ToList();
    }

    public static async Task<int> RestoreAsync(RegistryBackup backup, IProgress<string> progress)
    {
        var errors = 0;
        foreach (var file in Directory.GetFiles(backup.Folder, "*.reg").Order())
        {
            var bits = file.EndsWith("_32.reg", StringComparison.OrdinalIgnoreCase) ? 32 : 64;
            var (code, output) = await ProcessRunner.CaptureAsync(ProcessRunner.SystemExe("reg.exe"), $"import \"{file}\" /reg:{bits}");
            if (code != 0) { errors++; progress.Report($"⚠ {Path.GetFileName(file)}: {output.Trim()}"); }
        }
        progress.Report(errors == 0 ? $"{backup.Title} vollständig wiederhergestellt." : $"Wiederhergestellt mit {errors} Fehler(n).");
        return errors;
    }

    // ---------------- Prüfungen ----------------

    private static IEnumerable<RegistryIssue> OrphanedUninstallEntries()
    {
        const string root = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var (hive, view) in AllLocations)
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = baseKey.OpenSubKey(root);
            if (uninstall is null) continue;

            foreach (var sub in uninstall.GetSubKeyNames())
            {
                using var key = uninstall.OpenSubKey(sub);
                if (key is null) continue;
                if (Convert.ToInt32(key.GetValue("WindowsInstaller") ?? 0) == 1) continue; // MSI verwaltet sich selbst
                var name = key.GetValue("DisplayName") as string;
                var exe = CommandLine.ExtractExecutable(key.GetValue("UninstallString") as string);
                if (name is null || !IsCheckablePath(exe) || File.Exists(exe)) continue;

                var location = key.GetValue("InstallLocation") as string;
                if (!string.IsNullOrWhiteSpace(location) && Directory.Exists(Environment.ExpandEnvironmentVariables(location))) continue;

                yield return new RegistryIssue
                {
                    Category = "Reste deinstallierter Programme",
                    Problem = $"„{name}“ – Deinstallationsprogramm fehlt",
                    Hive = hive, View = view, KeyPath = $@"{root}\{sub}",
                };
            }
        }
    }

    private static IEnumerable<RegistryIssue> OrphanedAppPaths()
    {
        const string root = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
        foreach (var (hive, view) in AllLocations)
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var appPaths = baseKey.OpenSubKey(root);
            if (appPaths is null) continue;

            foreach (var sub in appPaths.GetSubKeyNames())
            {
                using var key = appPaths.OpenSubKey(sub);
                var exe = CommandLine.ExtractExecutable(key?.GetValue(null) as string);
                if (!IsCheckablePath(exe) || File.Exists(exe)) continue;
                yield return new RegistryIssue
                {
                    Category = "Programmpfade",
                    Problem = $"{sub} → {exe} existiert nicht",
                    Hive = hive, View = view, KeyPath = $@"{root}\{sub}",
                };
            }
        }
    }

    private static IEnumerable<RegistryIssue> OrphanedRunEntries()
    {
        const string root = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        foreach (var (hive, view) in AllLocations)
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var run = baseKey.OpenSubKey(root);
            if (run is null) continue;

            foreach (var value in run.GetValueNames())
            {
                var exe = CommandLine.ExtractExecutable(run.GetValue(value)?.ToString());
                if (!IsCheckablePath(exe) || File.Exists(exe)) continue;
                yield return new RegistryIssue
                {
                    Category = "Autostart ins Leere",
                    Problem = $"„{value}“ startet {exe} – Datei fehlt",
                    Hive = hive, View = view, KeyPath = root, ValueName = value,
                };
            }
        }
    }

    private static IEnumerable<RegistryIssue> OrphanedSharedDlls()
    {
        const string root = @"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs";
        foreach (var (hive, view) in Machine64And32)
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var key = baseKey.OpenSubKey(root);
            if (key is null) continue;

            foreach (var value in key.GetValueNames())
            {
                if (!IsCheckablePath(value) || File.Exists(value)) continue;
                yield return new RegistryIssue
                {
                    Category = "Gemeinsame DLLs",
                    Problem = $"{value} existiert nicht",
                    Hive = hive, View = view, KeyPath = root, ValueName = value,
                };
            }
        }
    }

    private static IEnumerable<RegistryIssue> OrphanedInstallerFolders()
    {
        const string root = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\Folders";
        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(root);
        if (key is null) yield break;

        foreach (var value in key.GetValueNames())
        {
            if (!IsCheckablePath(value) || Directory.Exists(value)) continue;
            yield return new RegistryIssue
            {
                Category = "Installer-Ordner",
                Problem = $"{value} existiert nicht",
                Hive = RegistryHive.LocalMachine, View = RegistryView.Registry64, KeyPath = root, ValueName = value,
            };
        }
    }

    private static IEnumerable<RegistryIssue> OrphanedMuiCache()
    {
        const string root = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
        using var key = Registry.CurrentUser.OpenSubKey(root);
        if (key is null) yield break;

        foreach (var value in key.GetValueNames())
        {
            var exeEnd = value.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeEnd < 0) continue;
            var exe = value[..(exeEnd + 4)];
            if (!IsCheckablePath(exe) || File.Exists(exe)) continue;
            yield return new RegistryIssue
            {
                Category = "Programmnamen-Cache",
                Problem = $"{exe} existiert nicht",
                Hive = RegistryHive.CurrentUser, View = RegistryView.Registry64, KeyPath = root, ValueName = value,
            };
        }
    }

    // ---------------- Hilfen ----------------

    /// <summary>Nur absolute Pfade auf vorhandenen festen Laufwerken prüfen (keine USB-Sticks/Netzlaufwerke).</summary>
    private static bool IsCheckablePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        path = Environment.ExpandEnvironmentVariables(path);
        if (path.Length < 4 || path[1] != ':' || path[2] != '\\') return false;
        if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
        try
        {
            var drive = new DriveInfo(path[..1]);
            return drive.DriveType == DriveType.Fixed && drive.IsReady;
        }
        catch
        {
            return false;
        }
    }

    private static void Collect(List<RegistryIssue> list, Func<IEnumerable<RegistryIssue>> source)
    {
        try { list.AddRange(source()); }
        catch (Exception ex) { Log.Error("Registry-Prüfung fehlgeschlagen", ex); }
    }
}
