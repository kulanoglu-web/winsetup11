using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace FlottPC.Core.Infrastructure;

/// <summary>Startet Konsolenprogramme (sfc, dism, defrag …) und liefert ihre Ausgabe zeilenweise.</summary>
public static class ProcessRunner
{
    static ProcessRunner() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Codepage der Konsole (in Deutschland meist 850), sonst sind Umlaute kaputt.</summary>
    public static Encoding OemEncoding
    {
        get
        {
            try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
            catch { return Encoding.UTF8; }
        }
    }

    public static string SystemExe(string name) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), name);

    public static async Task<int> RunAsync(
        string fileName,
        string arguments,
        IProgress<string>? output = null,
        Encoding? encoding = null,
        CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding ?? OemEncoding,
            StandardErrorEncoding = encoding ?? OemEncoding,
        };

        using var process = new Process { StartInfo = psi };

        void OnData(object? _, DataReceivedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            // sfc/dism zeichnen Fortschrittsbalken mit \r – nur den letzten Stand weitergeben.
            var line = e.Data.Split('\r', StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault()?.Replace("\0", string.Empty).Trim();
            if (!string.IsNullOrEmpty(line)) output?.Report(line);
        }

        process.OutputDataReceived += OnData;
        process.ErrorDataReceived += OnData;

        Log.Info($"Starte: {fileName} {arguments}");
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* schon beendet */ }
            throw;
        }

        Log.Info($"Beendet mit Code {process.ExitCode}: {fileName}");
        return process.ExitCode;
    }

    public static async Task<(int ExitCode, string Output)> CaptureAsync(
        string fileName, string arguments, Encoding? encoding = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding ?? OemEncoding,
        };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"{fileName} ließ sich nicht starten.");
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        var err = await stderr;
        if (!string.IsNullOrWhiteSpace(err)) Log.Warn($"{fileName}: {err.Trim()}");
        return (process.ExitCode, await stdout);
    }

    /// <summary>PowerShell-Befehl ausführen, Ausgabe als UTF-8.</summary>
    public static Task<(int ExitCode, string Output)> PowerShellAsync(string script, CancellationToken ct = default)
    {
        var full = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ProgressPreference='SilentlyContinue'; " + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        return CaptureAsync(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            Encoding.UTF8, ct);
    }
}
