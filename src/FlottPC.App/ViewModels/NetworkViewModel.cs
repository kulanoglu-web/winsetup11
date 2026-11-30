using System.Collections.ObjectModel;
using FlottPC.Core.Network;
using FlottPC.Core.Repair;

namespace FlottPC.App.ViewModels;

public sealed class DnsResultViewModel
{
    public DnsResultViewModel(DnsResult result, bool isFastest, NetworkViewModel owner)
    {
        Result = result;
        IsFastest = isFastest;
        UseCommand = new AsyncCommand(() => owner.UseDnsAsync(result.Provider));
    }

    public DnsResult Result { get; }
    public bool IsFastest { get; }
    public string Name => Result.Provider.Name;
    public string Address => Result.Provider.Secondary is null ? Result.Provider.Primary : $"{Result.Provider.Primary} / {Result.Provider.Secondary}";
    public string Note => Result.Provider.Note;
    public string TimeText => Result.MedianMs is null ? "keine Antwort" : $"{Result.MedianMs:0} ms";
    public bool CanUse => Result.MedianMs is not null && Result.Provider.Secondary is not null;
    public AsyncCommand UseCommand { get; }
}

public sealed class NetworkViewModel : PageViewModel
{
    private string _currentDns = "–";
    private string _pingText = "–";
    private string _downloadText = "–";
    private string _autoTuningText = "–";
    private bool _autoTuningOk = true;
    private bool _uploadBlocked;

    public NetworkViewModel() : base("Internet", "")
    {
        BenchmarkCommand = new AsyncCommand(BenchmarkAsync);
        SpeedTestCommand = new AsyncCommand(SpeedTestAsync);
        AutomaticDnsCommand = new AsyncCommand(() => UseDnsAsync(NetworkService.Automatic));
        FixAutoTuningCommand = new AsyncCommand(FixAutoTuningAsync);
        ResetNetworkCommand = new AsyncCommand(ResetNetworkAsync);
    }

    public ObservableCollection<DnsResultViewModel> DnsResults { get; } = [];
    public AsyncCommand BenchmarkCommand { get; }
    public AsyncCommand SpeedTestCommand { get; }
    public AsyncCommand AutomaticDnsCommand { get; }
    public AsyncCommand FixAutoTuningCommand { get; }
    public AsyncCommand ResetNetworkCommand { get; }

    public string CurrentDns { get => _currentDns; private set => Set(ref _currentDns, value); }
    public string PingText { get => _pingText; private set => Set(ref _pingText, value); }
    public string DownloadText { get => _downloadText; private set => Set(ref _downloadText, value); }
    public string AutoTuningText { get => _autoTuningText; private set => Set(ref _autoTuningText, value); }

    public bool AutoTuningOk
    {
        get => _autoTuningOk;
        private set { if (Set(ref _autoTuningOk, value)) OnPropertyChanged(nameof(AutoTuningNeedsFix)); }
    }

    public bool AutoTuningNeedsFix => !AutoTuningOk;

    /// <summary>Schalter: Windows-Updates nicht an fremde PCs im Internet hochladen.</summary>
    public bool UploadBlocked
    {
        get => _uploadBlocked;
        set
        {
            if (value == _uploadBlocked) return;
            _uploadBlocked = value;
            OnPropertyChanged();
            _ = RunBusyAsync("Ändere Übermittlungsoptimierung …",
                _ => NetworkService.SetUploadToInternetBlockedAsync(value, LogProgress));
        }
    }

    public override Task OnFirstShowAsync() => RefreshAsync();

    private Task RefreshAsync() => RunBusyAsync("Lese Netzwerkeinstellungen …", async _ =>
    {
        var adapters = await Task.Run(NetworkService.GetActiveAdapters);
        CurrentDns = adapters.Count == 0 ? "keine aktive Verbindung" : NetworkService.DescribeCurrentDns(adapters);

        var level = await NetworkService.GetAutoTuningLevelAsync();
        AutoTuningOk = level is null || level.Equals("Normal", StringComparison.OrdinalIgnoreCase);
        AutoTuningText = level is null ? "unbekannt" : AutoTuningOk ? "Normal (optimal)" : $"{level} – bremst schnelle Leitungen";

        _uploadBlocked = NetworkService.IsUploadToInternetBlocked();
        OnPropertyChanged(nameof(UploadBlocked));
        StatusText = "Tipp: Erst „DNS testen“, dann den schnellsten Server übernehmen.";
    });

    private Task BenchmarkAsync() => RunBusyAsync("Teste DNS-Server …", async ct =>
    {
        var results = await NetworkService.BenchmarkDnsAsync(LogProgress, ct);
        DnsResults.Clear();
        var fastest = results.FirstOrDefault(r => r.MedianMs is not null);
        foreach (var r in results) DnsResults.Add(new DnsResultViewModel(r, r == fastest, this));
        StatusText = fastest is null ? "Kein DNS-Server hat geantwortet." : $"Am schnellsten: {fastest.Provider.Name} ({fastest.MedianMs:0} ms).";
    });

    internal async Task UseDnsAsync(DnsProvider provider)
    {
        if (!Dialogs.Confirm($"DNS-Server auf „{provider.Name}“ umstellen?\n\nGilt für alle aktiven Verbindungen. Zurück geht es jederzeit mit „Automatisch (Router)“.")) return;
        await RunBusyAsync($"Stelle DNS auf {provider.Name} um …", async _ =>
        {
            await NetworkService.SetDnsAsync(provider, LogProgress);
            StatusText = $"DNS steht jetzt auf {provider.Name}.";
        });
        await RefreshAsync();
    }

    private Task SpeedTestAsync() => RunBusyAsync("Messe Internetgeschwindigkeit …", async ct =>
    {
        PingText = "…";
        DownloadText = "…";
        var result = await NetworkService.SpeedTestAsync(LogProgress, ct);
        PingText = result.PingMs is null ? "keine Antwort" : $"{result.PingMs:0} ms";
        DownloadText = result.DownloadMbps is null ? "nicht messbar" : $"{result.DownloadMbps:0.0} Mbit/s";
        StatusText = "Messung abgeschlossen.";
    });

    private async Task FixAutoTuningAsync()
    {
        await RunBusyAsync("Setze TCP-Autotuning auf Normal …", _ => NetworkService.SetAutoTuningNormalAsync(LogProgress));
        await RefreshAsync();
    }

    private async Task ResetNetworkAsync()
    {
        var tool = RepairService.Tools.First(t => t.Name.StartsWith("Netzwerk", StringComparison.Ordinal));
        if (!Dialogs.Confirm($"{tool.Description}\n\nDanach ist ein Neustart nötig. Fortfahren?")) return;
        await RunBusyAsync("Setze Netzwerk zurück …", async ct =>
        {
            await RepairService.RunAsync(tool, LogProgress, ct);
            StatusText = "Netzwerk zurückgesetzt – bitte Windows neu starten.";
        });
    }
}
