using System.Collections.ObjectModel;
using FlottPC.Core.Drives;
using FlottPC.Core.Infrastructure;

namespace FlottPC.App.ViewModels;

public sealed class DriveItemViewModel : ObservableObject
{
    private string _fragmentationText = "";

    public DriveItemViewModel(DriveData data)
    {
        Data = data;
        _fragmentationText = data.Media == MediaKind.Ssd ? "SSD – wird per TRIM optimiert, nie defragmentiert" : "noch nicht analysiert";
    }

    public DriveData Data { get; }
    public string Title => string.IsNullOrWhiteSpace(Data.Label) ? $"Laufwerk ({Data.Letter})" : $"{Data.Label} ({Data.Letter})";
    public string MediaText => Data.Media == MediaKind.Unbekannt ? "Typ unbekannt" : Data.MediaText;
    public string HealthText => string.IsNullOrEmpty(Data.HealthText) ? "" : "Zustand: " + Data.HealthText;
    public double UsedPercent => Data.UsedPercent;
    public string SpaceText => $"{ByteFormat.Format(Data.FreeBytes)} frei von {ByteFormat.Format(Data.TotalBytes)}";
    public bool CanAnalyze => Data.Media != MediaKind.Ssd;
    public string OptimizeLabel => Data.Media == MediaKind.Ssd ? "TRIM ausführen" : "Optimieren";

    public string FragmentationText
    {
        get => _fragmentationText;
        set => Set(ref _fragmentationText, value);
    }
}

public sealed class DrivesViewModel : PageViewModel
{
    public DrivesViewModel() : base("Laufwerke", "")
    {
        RefreshCommand = new AsyncCommand(RefreshAsync);
        AnalyzeCommand = new AsyncCommand(p => AnalyzeAsync((DriveItemViewModel)p!));
        OptimizeCommand = new AsyncCommand(p => OptimizeAsync((DriveItemViewModel)p!));
    }

    public ObservableCollection<DriveItemViewModel> Drives { get; } = [];
    public AsyncCommand RefreshCommand { get; }
    public AsyncCommand AnalyzeCommand { get; }
    public AsyncCommand OptimizeCommand { get; }

    public override Task OnFirstShowAsync() => RefreshAsync();

    public Task RefreshAsync() => RunBusyAsync("Lese Laufwerke …", async _ =>
    {
        var drives = await DriveService.GetDrivesAsync();
        Drives.Clear();
        foreach (var d in drives) Drives.Add(new DriveItemViewModel(d));
        StatusText = "Windows optimiert Laufwerke normalerweise wöchentlich von selbst. Manuell lohnt es sich vor allem bei HDDs.";
    });

    private Task AnalyzeAsync(DriveItemViewModel drive) => RunBusyAsync($"Analysiere {drive.Data.Letter} …", async ct =>
    {
        drive.FragmentationText = "wird analysiert …";
        var percent = await DriveService.AnalyzeFragmentationAsync(drive.Data.Letter, ct);
        drive.FragmentationText = percent switch
        {
            null => "Analyse nicht möglich",
            < 5 => $"{percent} % fragmentiert – alles gut",
            < 15 => $"{percent} % fragmentiert – Optimieren empfohlen",
            _ => $"{percent} % fragmentiert – bitte optimieren",
        };
        AppendLog($"{drive.Title}: {drive.FragmentationText}");
    });

    private async Task OptimizeAsync(DriveItemViewModel drive)
    {
        if (drive.Data.Media == MediaKind.Hdd &&
            !Dialogs.Confirm($"{drive.Title} jetzt defragmentieren?\n\nDas kann bei großen Festplatten über eine Stunde dauern. Der PC bleibt nutzbar.")) return;

        await RunBusyAsync($"Optimiere {drive.Data.Letter} …", async ct =>
        {
            var code = await DriveService.OptimizeAsync(drive.Data.Letter, LogProgress, ct);
            drive.FragmentationText = code == 0 ? "optimiert" : $"beendet mit Code {code}";
            StatusText = $"{drive.Title}: {drive.FragmentationText}.";
        });
    }
}
