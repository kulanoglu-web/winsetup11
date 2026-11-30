using System.Collections.ObjectModel;
using FlottPC.Core.RegistryCleanup;

namespace FlottPC.App.ViewModels;

public sealed class RegistryIssueViewModel : ObservableObject
{
    private bool _isSelected = true;

    public RegistryIssueViewModel(RegistryIssue issue) => Issue = issue;

    public RegistryIssue Issue { get; }
    public string Category => Issue.Category;
    public string Problem => Issue.Problem;
    public string FullPath => Issue.FullPath;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

public sealed class RegistryViewModel : PageViewModel
{
    private string _summary = "Noch nicht geprüft.";
    private RegistryBackup? _selectedBackup;

    public RegistryViewModel() : base("Registry", "")
    {
        ScanCommand = new AsyncCommand(ScanAsync);
        FixCommand = new AsyncCommand(FixAsync, () => Issues.Count > 0);
        RestoreCommand = new AsyncCommand(RestoreAsync, () => SelectedBackup is not null);
        SelectAllCommand = new RelayCommand(() => SetAll(true));
        SelectNoneCommand = new RelayCommand(() => SetAll(false));
    }

    public ObservableCollection<RegistryIssueViewModel> Issues { get; } = [];
    public ObservableCollection<RegistryBackup> Backups { get; } = [];
    public AsyncCommand ScanCommand { get; }
    public AsyncCommand FixCommand { get; }
    public AsyncCommand RestoreCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand SelectNoneCommand { get; }

    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    public RegistryBackup? SelectedBackup
    {
        get => _selectedBackup;
        set { if (Set(ref _selectedBackup, value)) RestoreCommand.RaiseCanExecuteChanged(); }
    }

    public override Task OnFirstShowAsync()
    {
        LoadBackups();
        return Task.CompletedTask;
    }

    public Task ScanAsync() => RunBusyAsync("Durchsuche die Registry …", async ct =>
    {
        var issues = await RegistryCleaner.ScanAsync(ct);
        Issues.Clear();
        foreach (var i in issues.OrderBy(i => i.Category).ThenBy(i => i.Problem))
            Issues.Add(new RegistryIssueViewModel(i));
        Summary = issues.Count == 0 ? "Keine verwaisten Einträge gefunden." : $"{issues.Count} verwaiste Einträge gefunden.";
        StatusText = Summary;
        FixCommand.RaiseCanExecuteChanged();
    });

    private async Task FixAsync()
    {
        var selected = Issues.Where(i => i.IsSelected).Select(i => i.Issue).ToList();
        if (selected.Count == 0) return;
        if (!Dialogs.Confirm($"{selected.Count} Registry-Einträge entfernen?\n\nVorher wird automatisch eine Sicherung angelegt. Sie lässt sich unten auf dieser Seite jederzeit zurückspielen.")) return;

        await RunBusyAsync("Bereinige die Registry …", async ct =>
        {
            var (ok, failed, folder) = await RegistryCleaner.FixAsync(selected, LogProgress, ct);
            AppendLog($"{ok} Einträge entfernt, {failed} übersprungen. Sicherung: {folder}");
            StatusText = $"{ok} Einträge entfernt." + (failed > 0 ? $" {failed} übersprungen." : "");
        });
        LoadBackups();
        await ScanAsync();
    }

    private async Task RestoreAsync()
    {
        var backup = SelectedBackup;
        if (backup is null) return;
        if (!Dialogs.Confirm($"{backup.Title} zurückspielen?\n\nAlle damals entfernten Einträge werden wiederhergestellt.")) return;

        await RunBusyAsync("Stelle wieder her …", async _ =>
        {
            var errors = await Core.RegistryCleanup.RegistryCleaner.RestoreAsync(backup, LogProgress);
            StatusText = errors == 0 ? "Wiederherstellung abgeschlossen." : "Wiederherstellung mit Fehlern – siehe Protokoll.";
        });
    }

    private void LoadBackups()
    {
        Backups.Clear();
        foreach (var b in RegistryCleaner.GetBackups()) Backups.Add(b);
    }

    private void SetAll(bool value)
    {
        foreach (var i in Issues) i.IsSelected = value;
    }
}
