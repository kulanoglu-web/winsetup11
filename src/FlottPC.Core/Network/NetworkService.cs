using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using FlottPC.Core.Infrastructure;
using Microsoft.Win32;

namespace FlottPC.Core.Network;

public sealed record DnsProvider(string Name, string Primary, string? Secondary, string Note)
{
    public bool IsAutomatic => Primary.Length == 0;
}

public sealed record DnsResult(DnsProvider Provider, double? MedianMs, int Failures);

public sealed record SpeedResult(double? PingMs, double? DownloadMbps);

public sealed record NetworkAdapter(string Name, string Description, IReadOnlyList<string> DnsServers);

/// <summary>
/// Internet-Optimierung, die messbar wirkt: schnellster DNS-Server, TCP-Autotuning,
/// keine Update-Uploads ins Internet. Keine „Registry-Tweaks“ aus Foren, die nichts bringen.
/// </summary>
public static class NetworkService
{
    public static IReadOnlyList<DnsProvider> Providers { get; } =
    [
        new("Cloudflare", "1.1.1.1", "1.0.0.1", "sehr schnell, datenschutzfreundlich"),
        new("Google", "8.8.8.8", "8.8.4.4", "schnell, weltweit verbreitet"),
        new("Quad9", "9.9.9.9", "149.112.112.112", "blockiert bekannte Schadseiten"),
        new("DNS4EU", "86.54.11.100", "86.54.11.200", "europäischer Anbieter (EU-Initiative)"),
    ];

    private static readonly string[] TestDomains =
        ["google.com", "wikipedia.org", "amazon.de", "youtube.com", "microsoft.com", "web.de", "spiegel.de", "ebay.de"];

    // ---------------- Adapter ----------------

    public static List<NetworkAdapter> GetActiveAdapters() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                        && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                                         && !g.Address.Equals(IPAddress.Any)))
            .Select(n => new NetworkAdapter(
                n.Name,
                n.Description,
                n.GetIPProperties().DnsAddresses
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => a.ToString()).ToList()))
            .ToList();

    /// <summary>Wer ist gerade eingestellt? (Name des Anbieters oder „Automatisch (Router)“)</summary>
    public static string DescribeCurrentDns(IReadOnlyList<NetworkAdapter> adapters)
    {
        var servers = adapters.SelectMany(a => a.DnsServers).Distinct().ToList();
        if (servers.Count == 0) return "unbekannt";
        var provider = Providers.FirstOrDefault(p => servers.Contains(p.Primary));
        return provider is not null ? provider.Name : $"Automatisch ({string.Join(", ", servers)})";
    }

    // ---------------- DNS-Test ----------------

    public static async Task<List<DnsResult>> BenchmarkDnsAsync(IProgress<string> progress, CancellationToken ct)
    {
        var current = GetActiveAdapters().SelectMany(a => a.DnsServers).Distinct().FirstOrDefault();
        var candidates = new List<DnsProvider>();
        if (current is not null && Providers.All(p => p.Primary != current))
            candidates.Add(new DnsProvider("Aktuell (Router/Anbieter)", current, null, "derzeit verwendet"));
        candidates.AddRange(Providers);

        var results = new List<DnsResult>();
        foreach (var provider in candidates)
        {
            ct.ThrowIfCancellationRequested();
            progress.Report($"Teste {provider.Name} ({provider.Primary}) …");
            var times = new List<double>();
            var failures = 0;
            // zweimal pro Domain: erster Lauf füllt den Cache des Servers, zählt aber mit
            foreach (var domain in TestDomains.Concat(TestDomains))
            {
                var ms = await QueryAsync(provider.Primary, domain, ct);
                if (ms is null) failures++;
                else times.Add(ms.Value);
            }
            var median = times.Count == 0 ? (double?)null : Median(times);
            results.Add(new DnsResult(provider, median, failures));
            progress.Report(median is null
                ? $"  {provider.Name}: keine Antwort"
                : $"  {provider.Name}: {median:0} ms" + (failures > 0 ? $" ({failures} ohne Antwort)" : ""));
        }
        return results.OrderBy(r => r.MedianMs ?? double.MaxValue).ToList();
    }

    /// <summary>Schickt eine einfache DNS-Anfrage (Typ A) per UDP und misst die Antwortzeit.</summary>
    private static async Task<double?> QueryAsync(string server, string domain, CancellationToken ct)
    {
        var id = (ushort)Random.Shared.Next(ushort.MaxValue);
        var packet = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in domain.Split('.'))
        {
            packet.Add((byte)label.Length);
            packet.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
        }
        packet.AddRange([0, 0, 1, 0, 1]); // Ende, Typ A, Klasse IN

        using var udp = new UdpClient(AddressFamily.InterNetwork);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(1500);
        try
        {
            var sw = Stopwatch.StartNew();
            await udp.SendAsync(packet.ToArray(), new IPEndPoint(IPAddress.Parse(server), 53), timeout.Token);
            while (true)
            {
                var response = await udp.ReceiveAsync(timeout.Token);
                if (response.Buffer.Length >= 2 && response.Buffer[0] == (byte)(id >> 8) && response.Buffer[1] == (byte)id)
                    return sw.Elapsed.TotalMilliseconds;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // Zeitüberschreitung
        }
        catch (SocketException)
        {
            return null;
        }
    }

    private static double Median(List<double> values)
    {
        var sorted = values.Order().ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    // ---------------- DNS umstellen ----------------

    public static async Task SetDnsAsync(DnsProvider provider, IProgress<string> progress)
    {
        await RestorePoint.EnsureAsync("DNS-Server geändert", progress);
        var netsh = ProcessRunner.SystemExe("netsh.exe");

        foreach (var adapter in GetActiveAdapters())
        {
            progress.Report($"{adapter.Name}: stelle DNS auf {provider.Name} …");
            int code;
            if (provider.IsAutomatic)
            {
                code = await ProcessRunner.RunAsync(netsh, $"interface ipv4 set dnsservers name=\"{adapter.Name}\" source=dhcp", progress);
            }
            else
            {
                code = await ProcessRunner.RunAsync(netsh, $"interface ipv4 set dnsservers name=\"{adapter.Name}\" static {provider.Primary} primary validate=no", progress);
                if (code == 0 && provider.Secondary is not null)
                    code = await ProcessRunner.RunAsync(netsh, $"interface ipv4 add dnsservers name=\"{adapter.Name}\" {provider.Secondary} index=2 validate=no", progress);
            }
            if (code != 0) progress.Report($"⚠ {adapter.Name}: netsh meldet Code {code}");
        }

        await ProcessRunner.RunAsync(ProcessRunner.SystemExe("ipconfig.exe"), "/flushdns", progress);
        Log.Info($"DNS gesetzt: {provider.Name}");
    }

    public static DnsProvider Automatic { get; } = new("Automatisch (vom Router)", "", null, "Standard von Windows");

    // ---------------- Geschwindigkeitstest ----------------

    public static async Task<SpeedResult> SpeedTestAsync(IProgress<string> progress, CancellationToken ct)
    {
        progress.Report("Messe Reaktionszeit (Ping) …");
        double? ping = null;
        using (var p = new Ping())
        {
            var times = new List<double>();
            for (var i = 0; i < 5; i++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var reply = await p.SendPingAsync("1.1.1.1", 1500);
                    if (reply.Status == IPStatus.Success) times.Add(reply.RoundtripTime);
                }
                catch (PingException) { }
            }
            if (times.Count > 0) ping = Median(times);
        }
        progress.Report(ping is null ? "Ping: keine Antwort" : $"Ping: {ping:0} ms");

        progress.Report("Messe Download (ca. 10 Sekunden) …");
        double? mbps = null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(12));

            var buffer = new byte[81920];
            long total = 0;
            var sw = Stopwatch.StartNew();
            try
            {
                using var response = await http.GetAsync("https://speed.cloudflare.com/__down?bytes=200000000",
                    HttpCompletionOption.ResponseHeadersRead, limit.Token);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
                sw.Restart();
                int read;
                while ((read = await stream.ReadAsync(buffer, limit.Token)) > 0) total += read;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Zeitlimit erreicht – bis dahin Geladenes zählt
            }
            if (total > 0 && sw.Elapsed.TotalSeconds > 0.5)
                mbps = total * 8 / sw.Elapsed.TotalSeconds / 1_000_000;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            progress.Report("Download-Test fehlgeschlagen: " + ex.Message);
        }
        progress.Report(mbps is null ? "Download: nicht messbar" : $"Download: {mbps:0.0} Mbit/s");
        return new SpeedResult(ping, mbps);
    }

    // ---------------- TCP-Autotuning ----------------

    /// <summary>„Normal“ ist optimal. „Disabled“/„Restricted“ (oft von Tuning-Tools gesetzt) bremst schnelle Leitungen.</summary>
    public static async Task<string?> GetAutoTuningLevelAsync()
    {
        var (code, output) = await ProcessRunner.PowerShellAsync(
            "(Get-NetTCPSetting -SettingName Internet -ErrorAction SilentlyContinue).AutoTuningLevelLocal");
        var level = output.Trim();
        return code == 0 && level.Length > 0 ? level : null;
    }

    public static async Task SetAutoTuningNormalAsync(IProgress<string> progress)
    {
        await RestorePoint.EnsureAsync("TCP-Einstellungen", progress);
        await ProcessRunner.RunAsync(ProcessRunner.SystemExe("netsh.exe"), "interface tcp set global autotuninglevel=normal", progress);
    }

    // ---------------- Übermittlungsoptimierung ----------------

    private const string DoPolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization";

    /// <summary>true = Windows lädt Updates nur noch mit PCs im eigenen Netz hoch, nicht ins Internet.</summary>
    public static bool IsUploadToInternetBlocked()
    {
        using var key = Registry.LocalMachine.OpenSubKey(DoPolicyPath);
        return key?.GetValue("DODownloadMode") is int mode && mode is 0 or 1 or 99 or 100;
    }

    public static async Task SetUploadToInternetBlockedAsync(bool blocked, IProgress<string> progress)
    {
        await RestorePoint.EnsureAsync("Übermittlungsoptimierung", progress);
        using var key = Registry.LocalMachine.CreateSubKey(DoPolicyPath, writable: true);
        if (blocked) key.SetValue("DODownloadMode", 1, RegistryValueKind.DWord); // nur lokales Netz
        else key.DeleteValue("DODownloadMode", throwOnMissingValue: false);
        progress.Report(blocked
            ? "Windows teilt Updates nur noch im eigenen Netzwerk, nicht mehr übers Internet."
            : "Übermittlungsoptimierung wieder auf Windows-Standard.");
    }
}
