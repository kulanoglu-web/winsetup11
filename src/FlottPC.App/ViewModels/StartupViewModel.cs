using System.Collections.ObjectModel;
using FlottPC.Core.Startup;

namespace FlottPC.App.ViewModels;

public sealed class StartupItemViewModel : ObservableObject
{
    private readonly StartupViewModel _owner;
    private bool _isEnabled;
    private bool _isChanging;

    public StartupItemViewModel(StartupEntry entry, StartupViewModel owner)
    {
        Entry = entry;
        _owner = owner;
        _isEnabled = entry.IsEnabled;
        OpenLocationCommand = new RelayCommand(() => StartupService.OpenLocation(entry));
    }

    public StartupEntry Entry { get; }
    public string Name => Entry.Name;
    public string Publisher => Entry.Publisher;
    public string SourceText => Entry.SourceText;
    public string Command => Entry.Command;
    public RelayCommand OpenLocationCommand { get; }

    /// <summary>Umschalten in der Liste wirkt sofort.</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isChanging || value == _isEnabled) return;
            _isEnabled = value;
            OnPropertyChanged();
            _ = ApplyAsync(value);
        }
    }

    private async Task ApplyAsync(bool enabled)
    {
        _isChanging = true;
        try
        {
            await StartupService.SetEnabledAsync(Entry, enabled, _owner.Progress);
            _owner.AppendLog($"{Name}: {(enabled ? "aktiviert" : "deaktiviert")}");
            _owner.UpdateCounts();
        }
        catch (Exception ex)
        {
            _isEnabled = !enabled;
            OnPropertyChanged(nameof(IsEnabled));
            _owner.AppendLog($"{Name}: konnte nicht geändert werden – {ex.Message}");
            Dialogs.Error($"„{Name}“ konnte nicht geändert werden:\n{ex.Message}");
        }
        finally
        {
            _isChanging = false;
        }
    }
}

public sealed class StartupViewModel : PageViewModel
{
    private StartupItemViewModel? _selected;

    public StartupViewModel() : base("Autostart", "")
    {
        RefreshCommand = new AsyncCommand(RefreshAsync);
    }

    public ObservableCollection<StartupItemViewModel> Entries { get; } = [];
    public AsyncCommand RefreshCommand { get; }
    internal IProgress<string> Progress => LogProgress;

    public StartupItemViewModel? Selected { get => _selected; set => Set(ref _selected, value); }

    public int EnabledCount => Entries.Count(e => e.IsEnabled);
    public string CountText => $"{EnabledCount} von {Entries.Count} Einträgen starten mit Windows.";

    public override Task OnFirstShowAsync() => RefreshAsync();

    public Task RefreshAsync() => RunBusyAsync("Lese Autostart-Einträge …", async _ =>
    {
        var entries = await StartupService.GetEntriesAsync();
        Entries.Clear();
        foreach (var e in entries) Entries.Add(new StartupItemViewModel(e, this));
        UpdateCounts();
        StatusText = "Tipp: Deaktivieren ist jederzeit umkehrbar. Es wird nichts gelöscht.";
    });

    internal void UpdateCounts()
    {
        OnPropertyChanged(nameof(EnabledCount));
        OnPropertyChanged(nameof(CountText));
    }
}
