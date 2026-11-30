using System.Collections.ObjectModel;
using FlottPC.Core.Programs;

namespace FlottPC.App.ViewModels;

public sealed class ProgramsViewModel : PageViewModel
{
    private List<InstalledProgram> _all = [];
    private string _search = "";
    private bool _showStoreApps = true;
    private InstalledProgram? _selected;

    public ProgramsViewModel() : base("Programme", "")
    {
        RefreshCommand = new AsyncCommand(RefreshAsync);
        UninstallCommand = new AsyncCommand(UninstallAsync, () => Selected is not null);
    }

    public ObservableCollection<InstalledProgram> Programs { get; } = [];
    public AsyncCommand RefreshCommand { get; }
    public AsyncCommand UninstallCommand { get; }

    public string SearchText
    {
        get => _search;
        set { if (Set(ref _search, value)) ApplyFilter(); }
    }

    public bool ShowStoreApps
    {
        get => _showStoreApps;
        set { if (Set(ref _showStoreApps, value)) ApplyFilter(); }
    }

    public InstalledProgram? Selected
    {
        get => _selected;
        set { if (Set(ref _selected, value)) UninstallCommand.RaiseCanExecuteChanged(); }
    }

    public string CountText => $"{Programs.Count} Programme";

    public override Task OnFirstShowAsync() => RefreshAsync();

    public Task RefreshAsync() => RunBusyAsync("Lese installierte Programme …", async _ =>
    {
        var desktop = await ProgramsService.GetDesktopProgramsAsync();
        _all = desktop;
        ApplyFilter();
        StatusText = "Lese Store-Apps …";
        var store = await ProgramsService.GetStoreAppsAsync();
        _all = desktop.Concat(store).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        ApplyFilter();
        StatusText = $"{desktop.Count} Desktop-Programme, {store.Count} Store-Apps.";
    });

    private async Task UninstallAsync()
    {
        var program = Selected;
        if (program is null) return;
        if (!Dialogs.Confirm($"„{program.Name}“ deinstallieren?\n\nBei Desktop-Programmen öffnet sich gleich deren eigener Deinstallationsassistent.")) return;

        await RunBusyAsync($"Deinstalliere {program.Name} …", async _ =>
        {
            await ProgramsService.UninstallAsync(program, LogProgress);
            StatusText = $"{program.Name}: Deinstallation abgeschlossen.";
        });
        await RefreshAsync();
    }

    private void ApplyFilter()
    {
        var query = _search.Trim();
        Programs.Clear();
        foreach (var p in _all)
        {
            if (!_showStoreApps && p.Kind == ProgramKind.Store) continue;
            if (query.Length > 0 &&
                !p.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) &&
                !p.Publisher.Contains(query, StringComparison.CurrentCultureIgnoreCase)) continue;
            Programs.Add(p);
        }
        OnPropertyChanged(nameof(CountText));
    }
}
