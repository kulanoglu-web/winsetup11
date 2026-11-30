using System.Text;
using FlottPC.Core.Infrastructure;

namespace FlottPC.Core.Repair;

/// <summary>Ein Schritt ist entweder ein Konsolenbefehl oder eigene C#-Logik.</summary>
public sealed class RepairStep
{
    public string? File { get; init; }
    public string Arguments { get; init; } = "";
    public Encoding? Encoding { get; init; }
    public Func<IProgress<string>, CancellationToken, Task>? Action { get; init; }

    /// <summary>Exit-Codes, die kein Fehler sind (z. B. „Dienst war schon gestoppt“).</summary>
    public int[] AcceptedExitCodes { get; init; } = [0];

    public static RepairStep Cmd(string exe, string args, Encoding? encoding = null, params int[] accepted) => new()
    {
        File = ProcessRunner.SystemExe(exe),
        Arguments = args,
        Encoding = encoding,
        AcceptedExitCodes = accepted.Length == 0 ? [0] : accepted,
    };
}

public sealed class RepairTool
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public string Duration { get; init; } = "";
    public bool NeedsReboot { get; init; }
    public bool ChangesSystem { get; init; } = true;
    public required IReadOnlyList<RepairStep> Steps { get; init; }
}

public static class RepairService
{
    public static IReadOnlyList<RepairTool> Tools { get; } =
    [
        new RepairTool
        {
            Name = "Windows reparieren (empfohlen)",
            Description = "Repariert erst das Windows-Abbild (DISM) und prüft dann alle Systemdateien (SFC). Das ist die Reihenfolge, die Microsoft empfiehlt.",
            Duration = "15–45 Min.",
            Steps =
            [
                RepairStep.Cmd("dism.exe", "/Online /Cleanup-Image /RestoreHealth"),
                RepairStep.Cmd("sfc.exe", "/scannow", Encoding.Unicode, 0, 1),
            ],
        },
        new RepairTool
        {
            Name = "Nur Systemdateien prüfen (SFC)",
            Description = "Findet beschädigte Windows-Dateien und ersetzt sie.",
            Duration = "5–15 Min.",
            // sfc gibt seine Ausgabe in UTF-16 aus, wenn sie umgeleitet wird
            Steps = [RepairStep.Cmd("sfc.exe", "/scannow", Encoding.Unicode, 0, 1)],
        },
        new RepairTool
        {
            Name = "Laufwerk auf Fehler prüfen",
            Description = "Prüft das Dateisystem von Laufwerk C: im laufenden Betrieb (chkdsk /scan). Ändert nichts ohne Rückfrage.",
            Duration = "2–10 Min.",
            ChangesSystem = false,
            Steps = [RepairStep.Cmd("chkdsk.exe", $"{SystemInfo.SystemDrive.TrimEnd('\\')} /scan", null, 0, 1, 2, 3)],
        },
        new RepairTool
        {
            Name = "Komponentenspeicher aufräumen",
            Description = "Entfernt alte, ersetzte Windows-Update-Bestandteile (WinSxS). Gibt oft mehrere GB frei.",
            Duration = "5–20 Min.",
            Steps = [RepairStep.Cmd("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup")],
        },
        new RepairTool
        {
            Name = "Netzwerk zurücksetzen",
            Description = "Leert den DNS-Cache und setzt Winsock und TCP/IP zurück. Hilft bei „Internet geht nicht“.",
            Duration = "< 1 Min.",
            NeedsReboot = true,
            Steps =
            [
                RepairStep.Cmd("ipconfig.exe", "/flushdns"),
                RepairStep.Cmd("netsh.exe", "winsock reset"),
                RepairStep.Cmd("netsh.exe", "int ip reset", null, 0, 1),
            ],
        },
        new RepairTool
        {
            Name = "Windows Update reparieren",
            Description = "Stoppt die Update-Dienste, setzt den Update-Zwischenspeicher zurück und startet die Dienste neu. Hilft, wenn Updates hängen oder fehlschlagen.",
            Duration = "1–3 Min.",
            Steps =
            [
                RepairStep.Cmd("net.exe", "stop wuauserv /y", null, 0, 2),
                RepairStep.Cmd("net.exe", "stop bits /y", null, 0, 2),
                RepairStep.Cmd("net.exe", "stop cryptsvc /y", null, 0, 2),
                new RepairStep { Action = RenameUpdateFoldersAsync },
                RepairStep.Cmd("net.exe", "start cryptsvc", null, 0, 2),
                RepairStep.Cmd("net.exe", "start bits", null, 0, 2),
                RepairStep.Cmd("net.exe", "start wuauserv", null, 0, 2),
            ],
        },
    ];

    public static async Task<bool> RunAsync(RepairTool tool, IProgress<string> progress, CancellationToken ct)
    {
        if (tool.ChangesSystem) await RestorePoint.EnsureAsync(tool.Name, progress);

        progress.Report($"▶ {tool.Name}");
        var ok = true;
        foreach (var step in tool.Steps)
        {
            ct.ThrowIfCancellationRequested();
            if (step.Action is not null)
            {
                await step.Action(progress, ct);
                continue;
            }

            progress.Report($"> {Path.GetFileName(step.File)} {step.Arguments}");
            var code = await ProcessRunner.RunAsync(step.File!, step.Arguments, progress, step.Encoding, ct);
            if (!step.AcceptedExitCodes.Contains(code))
            {
                ok = false;
                progress.Report($"⚠ Beendet mit Code {code}.");
            }
        }

        progress.Report(ok ? "✔ Fertig." : "Fertig, aber mit Warnungen – Details oben.");
        if (tool.NeedsReboot) progress.Report("Bitte Windows neu starten, damit die Änderungen wirken.");
        return ok;
    }

    private static Task RenameUpdateFoldersAsync(IProgress<string> progress, CancellationToken ct) => Task.Run(() =>
    {
        var suffix = ".flottpc-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string[] folders =
        [
            Path.Combine(SystemInfo.WindowsDirectory, "SoftwareDistribution"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "catroot2"),
        ];
        foreach (var folder in folders)
        {
            if (!Directory.Exists(folder)) continue;
            try
            {
                Directory.Move(folder, folder + suffix);
                progress.Report($"Umbenannt: {folder} → {Path.GetFileName(folder + suffix)}");
            }
            catch (Exception ex)
            {
                progress.Report($"⚠ {folder} konnte nicht umbenannt werden: {ex.Message}");
            }
        }
    }, ct);
}
