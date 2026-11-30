using System.Diagnostics.Eventing.Reader;
using System.Management;
using FlottPC.Core.Infrastructure;
using Microsoft.Win32;

namespace FlottPC.Core.Repair;

public enum Severity { Ok, Hinweis, Warnung, Problem }

public sealed class Finding
{
    public required Severity Severity { get; init; }
    public required string Title { get; init; }
    public string Detail { get; init; } = "";
    public string? FixLabel { get; init; }
    public Func<IProgress<string>, Task>? Fix { get; init; }

    /// <summary>Seite der App, die beim Lösen hilft (z. B. „Treiber“).</summary>
    public string? RelatedPage { get; init; }
}

/// <summary>Sucht nach typischen Ursachen für einen langsamen oder instabilen PC.</summary>
public static class DiagnosticsService
{
    public static Task<List<Finding>> RunAsync() => Task.Run(() =>
    {
        var findings = new List<Finding>();
        Check(findings, CheckFreeSpace);
        Check(findings, CheckPendingReboot);
        Check(findings, CheckUptime);
        Check(findings, CheckDiskHealth);
        Check(findings, CheckProblemDevices);
        Check(findings, CheckCrashes);
        Check(findings, CheckWindowsUpdateService);
        Check(findings, CheckAntivirus);
        Check(findings, CheckFirewall);
        return findings.OrderByDescending(f => f.Severity).ToList();
    });

    private static void Check(List<Finding> findings, Func<Finding?> check)
    {
        try
        {
            var finding = check();
            if (finding is not null) findings.Add(finding);
        }
        catch (Exception ex)
        {
            Log.Error($"Prüfung {check.Method.Name} fehlgeschlagen", ex);
        }
    }

    private static Finding CheckFreeSpace()
    {
        var drive = new DriveInfo(SystemInfo.SystemDrive);
        var percent = 100.0 * drive.AvailableFreeSpace / drive.TotalSize;
        var text = $"{ByteFormat.Format(drive.AvailableFreeSpace)} frei ({percent:0} %).";
        return percent switch
        {
            < 5 => new Finding { Severity = Severity.Problem, Title = "Systemlaufwerk fast voll", Detail = text + " Windows wird dadurch spürbar langsamer und Updates scheitern.", RelatedPage = "Bereinigung", FixLabel = "Bereinigen" },
            < 12 => new Finding { Severity = Severity.Warnung, Title = "Wenig Platz auf dem Systemlaufwerk", Detail = text, RelatedPage = "Bereinigung", FixLabel = "Bereinigen" },
            _ => new Finding { Severity = Severity.Ok, Title = "Genug freier Speicher", Detail = text },
        };
    }

    private static Finding? CheckPendingReboot()
    {
        using var lm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        var pending =
            lm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending") is not null ||
            lm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired") is not null;
        return pending
            ? new Finding { Severity = Severity.Warnung, Title = "Neustart ausstehend", Detail = "Updates warten auf einen Neustart. Bis dahin kann Windows langsamer sein." }
            : null;
    }

    private static Finding? CheckUptime()
    {
        var uptime = SystemInfo.Uptime;
        return uptime.TotalDays >= 7
            ? new Finding
            {
                Severity = Severity.Hinweis,
                Title = $"Seit {uptime.Days} Tagen nicht neu gestartet",
                Detail = "Wegen „Schnellstart“ setzt Herunterfahren Windows nicht vollständig zurück. Ein echter Neustart räumt den Speicher auf.",
            }
            : null;
    }

    private static Finding? CheckDiskHealth()
    {
        var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT FriendlyName, HealthStatus FROM MSFT_PhysicalDisk"));
        var bad = new List<string>();
        foreach (ManagementObject disk in searcher.Get())
        {
            using (disk)
            {
                var status = Convert.ToUInt16(disk["HealthStatus"] ?? 0);
                if (status is 1 or 2) bad.Add($"{disk["FriendlyName"]}: {Drives.DriveService.HealthText(status)}");
            }
        }
        return bad.Count == 0
            ? new Finding { Severity = Severity.Ok, Title = "Laufwerke gesund" }
            : new Finding { Severity = Severity.Problem, Title = "Laufwerk meldet Probleme", Detail = string.Join("\n", bad) + "\nBitte wichtige Daten sofort sichern." };
    }

    private static Finding? CheckProblemDevices()
    {
        var devices = Drivers.DriverService.GetProblemDevices();
        return devices.Count == 0
            ? null
            : new Finding
            {
                Severity = Severity.Warnung,
                Title = $"{devices.Count} Gerät(e) mit Treiberproblemen",
                Detail = string.Join("\n", devices.Take(5).Select(d => $"{d.Name}: {d.ErrorText}")),
                RelatedPage = "Treiber",
                FixLabel = "Treiber suchen",
            };
    }

    private static Finding? CheckCrashes()
    {
        const long thirtyDaysMs = 30L * 24 * 60 * 60 * 1000;
        var query = new EventLogQuery("System", PathType.LogName,
            $"*[System[(EventID=41 and Provider[@Name='Microsoft-Windows-Kernel-Power']) or " +
            $"(EventID=1001 and Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'])) " +
            $"and TimeCreated[timediff(@SystemTime) <= {thirtyDaysMs}]]]");

        var count = 0;
        using (var reader = new EventLogReader(query))
        {
            while (reader.ReadEvent() is { } record)
            {
                record.Dispose();
                count++;
            }
        }

        return count switch
        {
            0 => null,
            < 3 => new Finding { Severity = Severity.Hinweis, Title = $"{count} unerwartete(r) Absturz/Abschaltung in 30 Tagen", Detail = "Einzelne Fälle (z. B. Stromausfall) sind unbedenklich." },
            _ => new Finding { Severity = Severity.Problem, Title = $"{count} Abstürze/Bluescreens in 30 Tagen", Detail = "Häufige Ursachen: Treiber, Überhitzung, defekter Arbeitsspeicher. Erst „Windows reparieren“ und Treiber-Updates versuchen.", RelatedPage = "Treiber", FixLabel = "Treiber prüfen" },
        };
    }

    private static Finding? CheckWindowsUpdateService()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\wuauserv");
        var start = Convert.ToInt32(key?.GetValue("Start") ?? 3);
        if (start != 4) return null;

        return new Finding
        {
            Severity = Severity.Problem,
            Title = "Windows Update ist deaktiviert",
            Detail = "Ohne Updates fehlen Sicherheits- und Treiberkorrekturen.",
            FixLabel = "Wieder einschalten",
            Fix = async progress =>
            {
                await RestorePoint.EnsureAsync("Windows Update einschalten", progress);
                await ProcessRunner.RunAsync(ProcessRunner.SystemExe("sc.exe"), "config wuauserv start= demand", progress);
                await ProcessRunner.RunAsync(ProcessRunner.SystemExe("net.exe"), "start wuauserv", progress);
            },
        };
    }

    private static Finding? CheckAntivirus()
    {
        using var searcher = new ManagementObjectSearcher(@"\\.\root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct");
        var products = new List<(string Name, bool On, bool Outdated)>();
        foreach (ManagementObject av in searcher.Get())
        {
            using (av)
            {
                var state = Convert.ToUInt32(av["productState"] ?? 0);
                products.Add((av["displayName"]?.ToString() ?? "?", (state & 0x1000) != 0, (state & 0xFF) == 0x10));
            }
        }

        if (products.Count == 0) return null; // z. B. Windows Server ohne Security Center
        if (!products.Any(p => p.On))
            return new Finding { Severity = Severity.Problem, Title = "Kein Virenschutz aktiv", Detail = "Gefunden, aber ausgeschaltet: " + string.Join(", ", products.Select(p => p.Name)) };

        var active = products.First(p => p.On);
        return active.Outdated
            ? new Finding { Severity = Severity.Warnung, Title = $"{active.Name}: Signaturen veraltet", Detail = "Bitte den Virenschutz aktualisieren." }
            : new Finding { Severity = Severity.Ok, Title = $"Virenschutz aktiv ({active.Name})" };
    }

    private static Finding? CheckFirewall()
    {
        using var searcher = new ManagementObjectSearcher(@"\\.\root\StandardCimv2", "SELECT Name, Enabled FROM MSFT_NetFirewallProfile");
        var off = new List<string>();
        foreach (ManagementObject profile in searcher.Get())
        {
            using (profile)
            {
                if (Convert.ToUInt16(profile["Enabled"] ?? 1) == 0) off.Add(profile["Name"]?.ToString() ?? "?");
            }
        }
        if (off.Count == 0) return null;

        return new Finding
        {
            Severity = Severity.Warnung,
            Title = "Windows-Firewall teilweise aus",
            Detail = "Ausgeschaltet für: " + string.Join(", ", off) + ". Falls eine andere Firewall installiert ist, ist das in Ordnung.",
            FixLabel = "Einschalten",
            Fix = async progress =>
            {
                await RestorePoint.EnsureAsync("Firewall einschalten", progress);
                await ProcessRunner.RunAsync(ProcessRunner.SystemExe("netsh.exe"), "advfirewall set allprofiles state on", progress);
            },
        };
    }
}
