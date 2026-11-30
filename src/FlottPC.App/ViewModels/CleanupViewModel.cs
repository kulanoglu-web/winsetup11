using System.Collections.ObjectModel;
using FlottPC.Core.Cleaning;
using FlottPC.Core.Infrastructure;

namespace FlottPC.App.ViewModels;

public sealed class CleanItemViewModel : ObservableObject
{
    private bool _isSelected;
    private long? _bytes;
    private string _note = "";

    public CleanItemViewModel(CleanTarget target)
    {
        Target = target;
        _isSelected = target.SelectedByDefault;
    }

    public CleanTarget Target { get; }
    public string Category => Target.Category;
    public string Name => Target.Name;
    public string Description => Target.Description;

    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public long? Bytes
    {
        get => _bytes;
        set { if (Set(ref _bytes, value)) OnPropertyChanged(nameof(SizeText)); }
    }

    public string SizeText => Bytes is null ? "" : ByteFormat.Format(Bytes.Value);

    public string Note { get => _note; set => Set(ref _note, value); }
}

public sealed class CleanupViewModel : PageViewModel
{
    private long _totalBytes;
    private bool _hasScanned;

    public CleanupViewModel() : base("Bereinigung", "")
    {
        Items = new ObservableCollection<CleanItemViewModel>(CleanerCatalog.Create().Select(t => new CleanItemViewModel(t)));
        ScanCommand = new AsyncCommand(ScanAsync);
        CleanCommand = new AsyncCommand(CleanAsync);
    }

    public ObservableCollection<CleanItemViewModel> Items { get; }
    public AsyncCommand ScanCommand { get; }
    public AsyncCommand CleanCommand { get; }

    public long TotalBytes
    {
        get => _totalBytes;
        private set { if (Set(ref _totalBytes, value)) OnPropertyChanged(nameof(TotalText)); }
    }

    public string TotalText => _hasScanned ? ByteFormat.Format(TotalBytes) : "–";

    public Task ScanAsync() => RunBusyAsync("Analysiere …", async ct =>
    {
        long total = 0;
        foreach (var item in Items)
        {
            item.Note = "";
            if (!item.IsSelected) { item.Bytes = null; continue; }
            item.Note = "wird geprüft …";
            var result = await item.Target.ScanAsync(ct);
            item.Bytes = result.Bytes;
            item.Note = result.Files > 0 ? $"{result.Files:N0} Dateien" : "";
            total += result.Bytes;
        }
        _hasScanned = true;
        TotalBytes = total;
        OnPropertyChanged(nameof(TotalText));
        StatusText = $"{ByteFormat.Format(total)} können freigegeben werden.";
    });

    private async Task CleanAsync()
    {
        var selected = Items.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0) return;
        if (!Dialogs.Confirm($"{selected.Count} Bereiche jetzt bereinigen?\n\nDie Dateien werden endgültig gelöscht (nicht in den Papierkorb).")) return;

        await RunBusyAsync("Bereinige …", async ct =>
        {
            long freed = 0;
            foreach (var item in selected)
            {
                var blocker = item.Target.FindRunningBlocker();
                if (blocker is not null)
                {
                    item.Note = $"übersprungen – bitte „{blocker}“ schließen";
                    AppendLog($"{item.Name}: übersprungen, {blocker} läuft noch.");
                    continue;
                }

                item.Note = "wird bereinigt …";
                var result = await item.Target.CleanAsync(ct);
                freed += result.FreedBytes;
                item.Bytes = Math.Max(0, (item.Bytes ?? 0) - result.FreedBytes);
                item.Note = result.Skipped > 0
                    ? $"{ByteFormat.Format(result.FreedBytes)} frei, {result.Skipped} Dateien in Benutzung"
                    : $"{ByteFormat.Format(result.FreedBytes)} frei";
                AppendLog($"{item.Name}: {item.Note}");
            }
            TotalBytes = Items.Where(i => i.IsSelected).Sum(i => i.Bytes ?? 0);
            StatusText = $"Fertig – {ByteFormat.Format(freed)} freigegeben.";
        });
    }
}
