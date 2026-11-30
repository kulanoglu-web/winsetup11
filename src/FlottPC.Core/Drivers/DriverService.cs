using System.Management;
using FlottPC.Core.Infrastructure;

namespace FlottPC.Core.Drivers;

public sealed record ProblemDevice(string Name, string DeviceId, uint ErrorCode, string ErrorText);

public sealed class DriverUpdate
{
    public required string Title { get; init; }
    public string DriverClass { get; init; } = "";
    public string Provider { get; init; } = "";
    public DateTime? Date { get; init; }
    internal object ComUpdate { get; init; } = null!;

    public string DateText => Date?.ToString("d") ?? "";
}

public sealed record DriverInstallResult(bool Success, bool RebootRequired, string Message);

/// <summary>
/// Treiber kommen ausschließlich über Windows Update (signiert, von Microsoft geprüft).
/// Keine Treiberdatenbanken von Drittanbietern – die sind die häufigste Quelle für Ärger.
/// </summary>
public static class DriverService
{
    public static List<ProblemDevice> GetProblemDevices()
    {
        var list = new List<ProblemDevice>();
        using var searcher = new ManagementObjectSearcher(
            "SELECT Name, DeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0");
        foreach (ManagementObject device in searcher.Get())
        {
            using (device)
            {
                var code = Convert.ToUInt32(device["ConfigManagerErrorCode"] ?? 0);
                if (code is 22 or 45) continue; // vom Nutzer deaktiviert / nicht angeschlossen
                list.Add(new ProblemDevice(
                    device["Name"]?.ToString() ?? "Unbekanntes Gerät",
                    device["DeviceID"]?.ToString() ?? "",
                    code,
                    ErrorText(code)));
            }
        }
        return list;
    }

    public static Task<List<DriverUpdate>> SearchAsync(IProgress<string> progress, CancellationToken ct) => Task.Run(() =>
    {
        progress.Report("Suche bei Windows Update nach Treibern … (kann einige Minuten dauern)");
        dynamic session = CreateSession();
        dynamic searcher = session.CreateUpdateSearcher();
        searcher.ServerSelection = 2; // ssWindowsUpdate (nicht nur WSUS)
        searcher.Online = true;
        dynamic result = searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0");

        var list = new List<DriverUpdate>();
        foreach (dynamic update in result.Updates)
        {
            ct.ThrowIfCancellationRequested();
            list.Add(new DriverUpdate
            {
                Title = (string)update.Title,
                DriverClass = TryGet(() => (string)update.DriverClass) ?? "",
                Provider = TryGet(() => (string)update.DriverProvider) ?? "",
                Date = TryGet<DateTime?>(() => (DateTime)update.DriverVerDate),
                ComUpdate = update,
            });
        }
        progress.Report($"{list.Count} Treiber-Update(s) gefunden.");
        return list;
    }, ct);

    public static async Task<DriverInstallResult> InstallAsync(IReadOnlyList<DriverUpdate> updates, IProgress<string> progress, CancellationToken ct)
    {
        if (updates.Count == 0) return new DriverInstallResult(true, false, "Nichts ausgewählt.");
        await RestorePoint.EnsureAsync("Treiber-Updates", progress);

        return await Task.Run(() =>
        {
            dynamic session = CreateSession();
            dynamic collection = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl")!)!;
            foreach (var u in updates)
            {
                dynamic com = u.ComUpdate;
                if (!(bool)com.EulaAccepted) com.AcceptEula();
                collection.Add(com);
            }

            ct.ThrowIfCancellationRequested();
            progress.Report($"Lade {updates.Count} Treiber herunter …");
            dynamic downloader = session.CreateUpdateDownloader();
            downloader.Updates = collection;
            downloader.Download();

            ct.ThrowIfCancellationRequested();
            progress.Report("Installiere …");
            dynamic installer = session.CreateUpdateInstaller();
            installer.Updates = collection;
            dynamic result = installer.Install();

            int code = result.ResultCode; // 2 = erfolgreich, 3 = mit Fehlern, 4 = fehlgeschlagen
            bool reboot = result.RebootRequired;
            for (var i = 0; i < updates.Count; i++)
            {
                dynamic single = result.GetUpdateResult(i);
                int c = single.ResultCode;
                progress.Report($"{(c == 2 ? "✔" : "✖")} {updates[i].Title}");
            }

            var message = code switch
            {
                2 => "Alle Treiber installiert.",
                3 => "Einige Treiber wurden installiert, andere nicht.",
                _ => "Installation fehlgeschlagen.",
            };
            Log.Info($"Treiberinstallation: Code {code}, Neustart {reboot}");
            return new DriverInstallResult(code is 2 or 3, reboot, message);
        }, ct);
    }

    private static dynamic CreateSession()
    {
        var type = Type.GetTypeFromProgID("Microsoft.Update.Session")
                   ?? throw new InvalidOperationException("Windows Update Agent nicht verfügbar.");
        dynamic session = Activator.CreateInstance(type)!;
        session.ClientApplicationID = "FlottPC";
        return session;
    }

    private static T? TryGet<T>(Func<T> getter)
    {
        try { return getter(); }
        catch { return default; }
    }

    private static string ErrorText(uint code) => code switch
    {
        1 => "Nicht richtig konfiguriert",
        3 => "Treiber beschädigt oder zu wenig Speicher",
        10 => "Gerät kann nicht gestartet werden",
        12 => "Nicht genügend freie Ressourcen",
        14 => "Neustart erforderlich",
        18 => "Treiber muss neu installiert werden",
        19 => "Registrierung beschädigt",
        21 => "Wird gerade entfernt",
        24 => "Nicht vorhanden oder nicht richtig installiert",
        28 => "Kein Treiber installiert",
        31 => "Treiber konnte nicht geladen werden",
        32 => "Treiberdienst deaktiviert",
        39 => "Treiber beschädigt oder fehlt",
        43 => "Gerät hat ein Problem gemeldet",
        48 => "Treiber wurde blockiert (bekannte Probleme)",
        52 => "Treibersignatur nicht prüfbar",
        _ => $"Fehlercode {code}",
    };
}
