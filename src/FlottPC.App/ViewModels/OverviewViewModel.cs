using FlottPC.Core.Infrastructure;

namespace FlottPC.App.ViewModels;

/// <summary>Startseite: ein Klick prüft alles und zeigt, wo es sich lohnt.</summary>
public sealed class OverviewViewModel : PageViewModel
{
    private readonly CleanupViewModel _cleanup;
    private readonly StartupViewModel _startup;
    private readonly RepairViewModel _repair;
    private bool _hasAnalyzed;

    public OverviewViewModel(CleanupViewModel cleanup, StartupViewModel startup, RepairViewModel repair, Action<string> navigate)
        : base("Übersicht", "")
    {
        _cleanup = cleanup;
        _startup = startup;
        _repair = repair;
        AnalyzeCommand = new AsyncCommand(AnalyzeAsync);
        NavigateCommand = new RelayCommand(p => navigate((string)p!));
    }

    public AsyncCommand AnalyzeCommand { get; }
    public RelayCommand NavigateCommand { get; }

    public string WindowsText => SystemInfo.WindowsVersionText;
    public string UptimeText
    {
        get
        {
            var up = SystemInfo.Uptime;
            return up.TotalDays >= 1 ? $"{up.Days} Tage, {up.Hours} Std." : $"{up.Hours} Std., {up.Minutes} Min.";
        }
    }

    public string SystemDriveText
    {
        get
        {
            try
            {
                var d = new DriveInfo(SystemInfo.SystemDrive);
                return $"{ByteFormat.Format(d.AvailableFreeSpace)} frei von {ByteFormat.Format(d.TotalSize)}";
            }
            catch { return "–"; }
        }
    }

    public string CleanupValue => _hasAnalyzed ? _cleanup.TotalText : "–";
    public string StartupValue => _hasAnalyzed ? _startup.EnabledCount.ToString() : "–";
    public string ProblemValue => _hasAnalyzed ? _repair.ProblemCount.ToString() : "–";
    public string HintText => _hasAnalyzed
        ? "Klicke auf eine Kachel, um die Details zu sehen und zu handeln."
        : "Starte die Analyse. Dabei wird noch nichts verändert.";

    private Task AnalyzeAsync() => RunBusyAsync("Analysiere den PC …", async _ =>
    {
        StatusText = "Suche überflüssige Dateien …";
        await _cleanup.ScanAsync();
        StatusText = "Lese Autostarts …";
        await _startup.RefreshAsync();
        _startup.WasShown = true;
        StatusText = "Prüfe Windows auf Probleme …";
        await _repair.DiagnoseAsync();

        _hasAnalyzed = true;
        OnPropertyChanged(nameof(CleanupValue));
        OnPropertyChanged(nameof(StartupValue));
        OnPropertyChanged(nameof(ProblemValue));
        OnPropertyChanged(nameof(HintText));
        OnPropertyChanged(nameof(UptimeText));
        OnPropertyChanged(nameof(SystemDriveText));
        StatusText = "Analyse abgeschlossen.";
    });
}
