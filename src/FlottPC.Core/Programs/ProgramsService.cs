using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FlottPC.Core.Infrastructure;
using FlottPC.Core.Startup;
using Microsoft.Win32;

namespace FlottPC.Core.Programs;

public enum ProgramKind { Desktop, Store }

public sealed class InstalledProgram
{
    public required string Name { get; init; }
    public string Version { get; init; } = "";
    public string Publisher { get; init; } = "";
    public DateTime? InstallDate { get; init; }
    public long? SizeBytes { get; init; }
    public ProgramKind Kind { get; init; }

    internal string? UninstallString { get; init; }
    internal string? ProductCode { get; init; }
    internal string? PackageFullName { get; init; }

    public string KindText => Kind == ProgramKind.Store ? "Store-App" : "Desktop";
    public string SizeText => SizeBytes is > 0 ? ByteFormat.Format(SizeBytes.Value) : "";
    public string InstallDateText => InstallDate?.ToString("d", CultureInfo.CurrentCulture) ?? "";
}

public static partial class ProgramsService
{
    private const string UninstallPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public static Task<List<InstalledProgram>> GetDesktopProgramsAsync() => Task.Run(() =>
    {
        var list = new List<InstalledProgram>();
        Read(list, RegistryHive.LocalMachine, RegistryView.Registry64);
        Read(list, RegistryHive.LocalMachine, RegistryView.Registry32);
        Read(list, RegistryHive.CurrentUser, RegistryView.Registry64);

        return list
            .GroupBy(p => (p.Name.ToLowerInvariant(), p.Version))
            .Select(g => g.First())
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    });

    public static async Task<List<InstalledProgram>> GetStoreAppsAsync()
    {
        const string script =
            "$apps = Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -eq 'Store' } | " +
            "Select-Object Name, PackageFullName, Version, @{n='Publisher';e={$_.Publisher -replace '^CN=([^,]+).*$','$1'}}, InstallLocation; " +
            "ConvertTo-Json -InputObject @($apps) -Compress";

        var (code, output) = await ProcessRunner.PowerShellAsync(script);
        if (code != 0 || string.IsNullOrWhiteSpace(output)) return [];

        try
        {
            var apps = JsonSerializer.Deserialize<List<AppxDto>>(output.Trim()) ?? [];
            return apps
                .Where(a => !string.IsNullOrEmpty(a.PackageFullName))
                .Select(a => new InstalledProgram
                {
                    Name = PrettyAppName(a.Name ?? a.PackageFullName!),
                    Version = a.Version ?? "",
                    Publisher = a.Publisher ?? "",
                    Kind = ProgramKind.Store,
                    PackageFullName = a.PackageFullName,
                })
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (JsonException ex)
        {
            Log.Error("Store-Apps nicht lesbar", ex);
            return [];
        }
    }

    /// <summary>
    /// Startet die Deinstallation. Desktop-Programme zeigen ihren eigenen Assistenten,
    /// damit der Nutzer Optionen (z. B. „Einstellungen behalten“) selbst wählen kann.
    /// </summary>
    public static async Task UninstallAsync(InstalledProgram program, IProgress<string>? progress = null)
    {
        await RestorePoint.EnsureAsync($"Deinstallation von {program.Name}", progress);
        progress?.Report($"Deinstalliere {program.Name} …");
        Log.Info($"Deinstallation: {program.Name} {program.Version}");

        if (program.Kind == ProgramKind.Store)
        {
            var (code, output) = await ProcessRunner.PowerShellAsync(
                $"Remove-AppxPackage -Package '{program.PackageFullName!.Replace("'", "''")}'");
            if (code != 0) throw new InvalidOperationException(output.Trim());
            return;
        }

        string file, args;
        if (program.ProductCode is not null)
        {
            file = ProcessRunner.SystemExe("msiexec.exe");
            args = $"/x {program.ProductCode}";
        }
        else if (!string.IsNullOrWhiteSpace(program.UninstallString))
        {
            (file, args) = CommandLine.Split(program.UninstallString);
        }
        else
        {
            throw new InvalidOperationException("Für dieses Programm ist kein Deinstallationsbefehl hinterlegt.");
        }

        using var process = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true })
                            ?? throw new InvalidOperationException("Deinstallationsprogramm ließ sich nicht starten.");
        await process.WaitForExitAsync();
        progress?.Report($"Deinstallationsprogramm beendet (Code {process.ExitCode}).");
    }

    private static void Read(List<InstalledProgram> list, RegistryHive hive, RegistryView view)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var root = baseKey.OpenSubKey(UninstallPath);
            if (root is null) return;

            foreach (var subName in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(subName);
                if (key is null) continue;

                var name = key.GetValue("DisplayName") as string;
                var uninstall = key.GetValue("UninstallString") as string;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(uninstall)) continue;
                if (Convert.ToInt32(key.GetValue("SystemComponent") ?? 0) == 1) continue;
                if (key.GetValue("ParentKeyName") is not null) continue; // Updates/Patches
                if (key.GetValue("ReleaseType") is string rt && (rt.Contains("Update") || rt.Contains("Hotfix"))) continue;

                var isMsi = Convert.ToInt32(key.GetValue("WindowsInstaller") ?? 0) == 1;
                var productCode = isMsi && GuidRegex().IsMatch(subName) ? subName : null;
                if (productCode is null && uninstall.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
                {
                    var match = GuidRegex().Match(uninstall);
                    if (match.Success) productCode = match.Value;
                }

                list.Add(new InstalledProgram
                {
                    Name = name.Trim(),
                    Version = key.GetValue("DisplayVersion") as string ?? "",
                    Publisher = (key.GetValue("Publisher") as string ?? "").Trim(),
                    InstallDate = ParseDate(key.GetValue("InstallDate") as string),
                    SizeBytes = key.GetValue("EstimatedSize") is int kb ? kb * 1024L : null,
                    Kind = ProgramKind.Desktop,
                    UninstallString = uninstall,
                    ProductCode = productCode,
                });
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Programmliste {hive}/{view} nicht lesbar", ex);
        }
    }

    private static DateTime? ParseDate(string? value) =>
        DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>„Microsoft.WindowsCalculator“ → „Windows Calculator“.</summary>
    private static string PrettyAppName(string name)
    {
        var lastDot = name.LastIndexOf('.');
        var core = lastDot >= 0 && lastDot < name.Length - 1 ? name[(lastDot + 1)..] : name;
        return CamelSplitRegex().Replace(core, " $1").Trim();
    }

    [GeneratedRegex(@"\{[0-9A-Fa-f\-]{36}\}")]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"(?<=[a-z])([A-Z])")]
    private static partial Regex CamelSplitRegex();

    private sealed class AppxDto
    {
        public string? Name { get; set; }
        public string? PackageFullName { get; set; }
        public string? Version { get; set; }
        public string? Publisher { get; set; }
        public string? InstallLocation { get; set; }
    }
}
