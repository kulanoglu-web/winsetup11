using System.Collections.ObjectModel;
using FlottPC.Core.Drivers;

namespace FlottPC.App.ViewModels;

public sealed class DriverUpdateViewModel : ObservableObject
{
    private bool _isSelected = true;

    public DriverUpdateViewModel(DriverUpdate update) => Update = update;

    public DriverUpdate Update { get; }
    public string Title => Update.Title;
    public string DriverClass => Update.DriverClass;
    public string Provider => Update.Provider;
    public string DateText => Update.DateText;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

public sealed class DriversViewModel : PageViewModel
{
    private string _searchState = "Noch nicht gesucht.";

    public DriversViewModel() : base("Treiber", "")
    {
        SearchCommand = new AsyncCommand(SearchAsync);
        InstallCommand = new AsyncCommand(InstallAsync, () => Updates.Count > 0);
    }

    public ObservableCollection<ProblemDevice> ProblemDevices { get; } = [];
    public ObservableCollection<DriverUpdateViewModel> Updates { get; } = [];
    public AsyncCommand SearchCommand { get; }
    public AsyncCommand InstallCommand { get; }

    public string SearchState { get => _searchState; private set => Set(ref _searchState, value); }
    public string DevicesText => ProblemDevices.Count == 0 ? "Alle Geräte arbeiten fehlerfrei." : $"{ProblemDevices.Count} Gerät(e) mit Problemen:";

    public override Task OnFirstShowAsync() => RunBusyAsync("Prüfe Geräte …", async _ =>
    {
        var devices = await Task.Run(DriverService.GetProblemDevices);
        ProblemDevices.Clear();
        foreach (var d in devices) ProblemDevices.Add(d);
        OnPropertyChanged(nameof(DevicesText));
        StatusText = "Treiber kommen ausschließlich über Windows Update (signiert und geprüft).";
    });

    private Task SearchAsync() => RunBusyAsync("Suche Treiber-Updates …", async ct =>
    {
        SearchState = "Suche läuft – das kann einige Minuten dauern …";
        var found = await DriverService.SearchAsync(LogProgress, ct);
        Updates.Clear();
        foreach (var u in found) Updates.Add(new DriverUpdateViewModel(u));
        SearchState = found.Count == 0 ? "Alle Treiber sind aktuell." : $"{found.Count} Treiber-Update(s) verfügbar.";
        InstallCommand.RaiseCanExecuteChanged();
        StatusText = SearchState;
    });

    private async Task InstallAsync()
    {
        var selected = Updates.Where(u => u.IsSelected).Select(u => u.Update).ToList();
        if (selected.Count == 0) return;
        if (!Dialogs.Confirm($"{selected.Count} Treiber installieren?\n\nVorher wird ein Wiederherstellungspunkt erstellt (falls aktiviert).")) return;

        await RunBusyAsync("Installiere Treiber …", async ct =>
        {
            var result = await DriverService.InstallAsync(selected, LogProgress, ct);
            StatusText = result.Message + (result.RebootRequired ? " Neustart erforderlich." : "");
            AppendLog(StatusText);
            if (result.RebootRequired) Dialogs.Info("Die Treiber sind installiert. Bitte Windows neu starten, damit sie aktiv werden.");
        });
        await SearchAsync();
    }
}
