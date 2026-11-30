using System.Diagnostics;
using FlottPC.Core.Infrastructure;
using Microsoft.Win32;

namespace FlottPC.Core.Startup;

public enum StartupSource
{
    RegistryUser,
    RegistryMachine,
    RegistryMachine32,
    StartupFolderUser,
    StartupFolderCommon,
    ScheduledTask,
    Service,
}

public sealed class StartupEntry
{
    public required string Name { get; init; }
    public required string Command { get; init; }
    public required StartupSource Source { get; init; }
    public string? ExecutablePath { get; init; }
    public string Publisher { get; init; } = "";
    public bool IsEnabled { get; internal set; }

    /// <summary>Registry-Wertname, Dateiname im Autostart-Ordner, Aufgabenpfad oder Dienstname.</summary>
    internal string Key { get; init; } = "";

    public string SourceText => Source switch
    {
        StartupSource.RegistryUser => "Registry (Benutzer)",
        StartupSource.RegistryMachine => "Registry (alle Benutzer)",
        StartupSource.RegistryMachine32 => "Registry (alle Benutzer, 32-Bit)",
        StartupSource.StartupFolderUser => "Autostart-Ordner (Benutzer)",
        StartupSource.StartupFolderCommon => "Autostart-Ordner (alle Benutzer)",
        StartupSource.ScheduledTask => "Geplante Aufgabe",
        StartupSource.Service => "Dienst",
        _ => Source.ToString(),
    };
}

/// <summary>
/// Liest und schaltet Autostarts. Deaktivieren funktioniert wie im Task-Manager
/// (StartupApproved-Schlüssel) – es wird nichts gelöscht, alles ist umkehrbar.
/// </summary>
public static class StartupService
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const string OwnStatePath = @"SOFTWARE\FlottPC\ServicesSetToManual";

    public static Task<List<StartupEntry>> GetEntriesAsync() => Task.Run(() =>
    {
        var list = new List<StartupEntry>();
        Collect(list, () => FromRun(RegistryHive.CurrentUser, RegistryView.Registry64, "Run", StartupSource.RegistryUser));
        Collect(list, () => FromRun(RegistryHive.LocalMachine, RegistryView.Registry64, "Run", StartupSource.RegistryMachine));
        Collect(list, () => FromRun(RegistryHive.LocalMachine, RegistryView.Registry32, "Run32", StartupSource.RegistryMachine32));
        Collect(list, () => FromFolder(Environment.SpecialFolder.Startup, RegistryHive.CurrentUser, StartupSource.StartupFolderUser));
        Collect(list, () => FromFolder(Environment.SpecialFolder.CommonStartup, RegistryHive.LocalMachine, StartupSource.StartupFolderCommon));
        Collect(list, FromScheduledTasks);
        Collect(list, FromServices);
        return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    });

    public static async Task SetEnabledAsync(StartupEntry entry, bool enabled, IProgress<string>? progress = null)
    {
        if (entry.IsEnabled == enabled) return;
        await RestorePoint.EnsureAsync("Autostart geändert", progress);

        await Task.Run(async () =>
        {
            switch (entry.Source)
            {
                case StartupSource.RegistryUser:
                    WriteApproved(RegistryHive.CurrentUser, "Run", entry.Key, enabled);
                    break;
                case StartupSource.RegistryMachine:
                    WriteApproved(RegistryHive.LocalMachine, "Run", entry.Key, enabled);
                    break;
                case StartupSource.RegistryMachine32:
                    WriteApproved(RegistryHive.LocalMachine, "Run32", entry.Key, enabled);
                    break;
                case StartupSource.StartupFolderUser:
                    WriteApproved(RegistryHive.CurrentUser, "StartupFolder", entry.Key, enabled);
                    break;
                case StartupSource.StartupFolderCommon:
                    WriteApproved(RegistryHive.LocalMachine, "StartupFolder", entry.Key, enabled);
                    break;
                case StartupSource.ScheduledTask:
                    SetTaskEnabled(entry.Key, enabled);
                    break;
                case StartupSource.Service:
                    await SetServiceAutoStartAsync(entry.Key, enabled);
                    break;
            }
        });

        entry.IsEnabled = enabled;
        Log.Info($"Autostart {(enabled ? "aktiviert" : "deaktiviert")}: {entry.Name} ({entry.SourceText})");
    }

    public static void OpenLocation(StartupEntry entry)
    {
        var path = entry.Source is StartupSource.StartupFolderUser or StartupSource.StartupFolderCommon
            ? Path.Combine(Environment.GetFolderPath(entry.Source == StartupSource.StartupFolderUser
                ? Environment.SpecialFolder.Startup
                : Environment.SpecialFolder.CommonStartup), entry.Key)
            : entry.ExecutablePath;

        if (path is not null && File.Exists(path))
            Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    // ---------- Registry „Run“ ----------

    private static IEnumerable<StartupEntry> FromRun(RegistryHive hive, RegistryView view, string approvedName, StartupSource source)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
        using var run = baseKey.OpenSubKey(RunPath);
        if (run is null) yield break;

        using var approvedBase = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var approved = approvedBase.OpenSubKey(ApprovedPath + approvedName);

        foreach (var name in run.GetValueNames())
        {
            if (string.IsNullOrEmpty(name)) continue;
            var command = run.GetValue(name)?.ToString() ?? "";
            var exe = CommandLine.ExtractExecutable(command);
            yield return new StartupEntry
            {
                Name = name,
                Key = name,
                Command = command,
                Source = source,
                ExecutablePath = exe,
                Publisher = GetPublisher(exe),
                IsEnabled = IsApproved(approved, name),
            };
        }
    }

    // ---------- Autostart-Ordner ----------

    private static IEnumerable<StartupEntry> FromFolder(Environment.SpecialFolder folder, RegistryHive hive, StartupSource source)
    {
        var dir = Environment.GetFolderPath(folder);
        if (!Directory.Exists(dir)) yield break;

        using var approvedBase = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var approved = approvedBase.OpenSubKey(ApprovedPath + "StartupFolder");

        foreach (var file in Directory.EnumerateFiles(dir))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

            var target = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Shortcut.ResolveTarget(file) : file;
            yield return new StartupEntry
            {
                Name = Path.GetFileNameWithoutExtension(file),
                Key = fileName,
                Command = target ?? file,
                Source = source,
                ExecutablePath = target,
                Publisher = GetPublisher(target),
                IsEnabled = IsApproved(approved, fileName),
            };
        }
    }

    // ---------- Geplante Aufgaben (Anmeldung/Systemstart) ----------

    private static IEnumerable<StartupEntry> FromScheduledTasks()
    {
        var result = new List<StartupEntry>();
        var type = Type.GetTypeFromProgID("Schedule.Service");
        if (type is null) return result;

        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        WalkTaskFolder(service.GetFolder("\\"), result);
        return result;
    }

    private static void WalkTaskFolder(dynamic folder, List<StartupEntry> result)
    {
        string folderPath = folder.Path;
        // Windows-eigene Aufgaben nicht anbieten – Deaktivieren kann das System beschädigen.
        if (folderPath.StartsWith(@"\Microsoft", StringComparison.OrdinalIgnoreCase)) return;

        foreach (dynamic task in folder.GetTasks(1)) // TASK_ENUM_HIDDEN
        {
            try
            {
                dynamic definition = task.Definition;
                var atStartup = false;
                foreach (dynamic trigger in definition.Triggers)
                {
                    int triggerType = trigger.Type;
                    if (triggerType is 8 or 9) atStartup = true; // BOOT, LOGON
                }
                if (!atStartup) continue;

                string command = "";
                string? exe = null;
                foreach (dynamic action in definition.Actions)
                {
                    if ((int)action.Type != 0) continue; // nur „Programm starten“
                    string path = action.Path ?? "";
                    string args = action.Arguments ?? "";
                    exe = CommandLine.ExtractExecutable(path);
                    command = $"{path} {args}".Trim();
                    break;
                }

                string name = task.Name;
                string taskPath = task.Path;
                result.Add(new StartupEntry
                {
                    Name = name,
                    Key = taskPath,
                    Command = command,
                    Source = StartupSource.ScheduledTask,
                    ExecutablePath = exe,
                    Publisher = GetPublisher(exe),
                    IsEnabled = task.Enabled,
                });
            }
            catch (Exception ex)
            {
                Log.Warn("Aufgabe übersprungen: " + ex.Message);
            }
        }

        foreach (dynamic sub in folder.GetFolders(0))
            WalkTaskFolder(sub, result);
    }

    private static void SetTaskEnabled(string taskPath, bool enabled)
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        service.Connect();
        var folderPath = taskPath[..taskPath.LastIndexOf('\\')];
        dynamic folder = service.GetFolder(folderPath.Length == 0 ? "\\" : folderPath);
        dynamic task = folder.GetTask(taskPath[(taskPath.LastIndexOf('\\') + 1)..]);
        task.Enabled = enabled;
    }

    // ---------- Dienste von Drittanbietern ----------

    private static IEnumerable<StartupEntry> FromServices()
    {
        var windowsDir = SystemInfo.WindowsDirectory;
        var ownManual = ReadOwnManualServices();

        using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        if (services is null) yield break;

        foreach (var name in services.GetSubKeyNames())
        {
            using var key = services.OpenSubKey(name);
            if (key is null) continue;

            var type = Convert.ToInt32(key.GetValue("Type") ?? 0);
            if ((type & 0x30) == 0) continue; // nur Win32-Dienste, keine Treiber

            var start = Convert.ToInt32(key.GetValue("Start") ?? 3);
            var setByUs = ownManual.Contains(name);
            if (start != 2 && !(start == 3 && setByUs)) continue;

            var imagePath = key.GetValue("ImagePath")?.ToString() ?? "";
            var exe = CommandLine.ExtractExecutable(imagePath);
            if (exe is null || exe.StartsWith(windowsDir, StringComparison.OrdinalIgnoreCase)) continue;

            var display = key.GetValue("DisplayName")?.ToString();
            if (string.IsNullOrWhiteSpace(display) || display.StartsWith('@')) display = name;

            yield return new StartupEntry
            {
                Name = display,
                Key = name,
                Command = imagePath,
                Source = StartupSource.Service,
                ExecutablePath = exe,
                Publisher = GetPublisher(exe),
                IsEnabled = start == 2,
            };
        }
    }

    /// <summary>Aktiv = automatischer Start, deaktiviert = „Manuell“ (startet nur bei Bedarf).</summary>
    private static async Task SetServiceAutoStartAsync(string serviceName, bool enabled)
    {
        var (code, output) = await ProcessRunner.CaptureAsync(
            ProcessRunner.SystemExe("sc.exe"), $"config \"{serviceName}\" start= {(enabled ? "auto" : "demand")}");
        if (code != 0) throw new InvalidOperationException($"Dienst konnte nicht umgestellt werden: {output.Trim()}");

        using var key = Registry.LocalMachine.CreateSubKey(OwnStatePath);
        if (enabled) key.DeleteValue(serviceName, throwOnMissingValue: false);
        else key.SetValue(serviceName, DateTime.Now.ToString("s"));
    }

    private static HashSet<string> ReadOwnManualServices()
    {
        using var key = Registry.LocalMachine.OpenSubKey(OwnStatePath);
        return new HashSet<string>(key?.GetValueNames() ?? [], StringComparer.OrdinalIgnoreCase);
    }

    // ---------- StartupApproved ----------

    private static bool IsApproved(RegistryKey? approved, string valueName)
    {
        if (approved?.GetValue(valueName) is not byte[] data || data.Length == 0) return true;
        return (data[0] & 1) == 0; // 02/06 = an, 03/07 = aus
    }

    private static void WriteApproved(RegistryHive hive, string approvedName, string valueName, bool enabled)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = baseKey.CreateSubKey(ApprovedPath + approvedName, writable: true);
        var data = new byte[12];
        data[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(data, 4);
        key.SetValue(valueName, data, RegistryValueKind.Binary);
    }

    // ---------- Hilfen ----------

    private static void Collect(List<StartupEntry> list, Func<IEnumerable<StartupEntry>> source)
    {
        try { list.AddRange(source()); }
        catch (Exception ex) { Log.Error("Autostart-Quelle nicht lesbar", ex); }
    }

    private static string GetPublisher(string? exe)
    {
        if (exe is null || !File.Exists(exe)) return "";
        try { return FileVersionInfo.GetVersionInfo(exe).CompanyName?.Trim() ?? ""; }
        catch { return ""; }
    }
}

public static class CommandLine
{
    /// <summary>Holt den Programmpfad aus einer Befehlszeile wie <c>"C:\x\a.exe" --tray</c>.</summary>
    public static string? ExtractExecutable(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var cmd = Environment.ExpandEnvironmentVariables(command.Trim());

        if (cmd.StartsWith(@"\??\", StringComparison.Ordinal)) cmd = cmd[4..];
        if (cmd.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            cmd = Path.Combine(SystemInfo.WindowsDirectory, cmd[12..]);

        if (cmd.StartsWith('"'))
        {
            var end = cmd.IndexOf('"', 1);
            return end > 1 ? cmd[1..end] : cmd.Trim('"');
        }

        var exeIndex = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIndex > 0) return cmd[..(exeIndex + 4)];

        var space = cmd.IndexOf(' ');
        return space > 0 ? cmd[..space] : cmd;
    }

    /// <summary>Trennt Programm und Argumente.</summary>
    public static (string File, string Arguments) Split(string command)
    {
        var exe = ExtractExecutable(command) ?? command;
        var cmd = Environment.ExpandEnvironmentVariables(command.Trim());
        var rest = cmd.StartsWith('"') ? cmd[(Math.Min(cmd.Length, exe.Length + 2))..] :
            cmd.Length > exe.Length ? cmd[exe.Length..] : "";
        return (exe, rest.Trim());
    }
}

internal static class Shortcut
{
    public static string? ResolveTarget(string lnkPath)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic link = shell.CreateShortcut(lnkPath);
            string target = link.TargetPath;
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        catch
        {
            return null;
        }
    }
}
