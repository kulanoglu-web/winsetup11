using FlottPC.Core.Infrastructure;

namespace FlottPC.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private PageViewModel _current;

    public MainViewModel()
    {
        var cleanup = new CleanupViewModel();
        var startup = new StartupViewModel();
        var repair = new RepairViewModel(Navigate);
        var overview = new OverviewViewModel(cleanup, startup, repair, Navigate);

        Pages =
        [
            overview,
            cleanup,
            new RegistryViewModel(),
            startup,
            new ProgramsViewModel(),
            new NetworkViewModel(),
            new DrivesViewModel(),
            repair,
            new DriversViewModel(),
        ];
        _current = overview;
        overview.WasShown = true;
    }

    public IReadOnlyList<PageViewModel> Pages { get; }

    public PageViewModel Current
    {
        get => _current;
        set
        {
            if (value is null || !Set(ref _current, value)) return;
            if (!value.WasShown)
            {
                value.WasShown = true;
                _ = value.OnFirstShowAsync();
            }
        }
    }

    public bool CreateRestorePoints
    {
        get => RestorePoint.Enabled;
        set
        {
            RestorePoint.Enabled = value;
            OnPropertyChanged();
        }
    }

    public bool IsAdministrator { get; } = SystemInfo.IsAdministrator();

    public string VersionText => "Version " + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "?");

    public void Navigate(string title)
    {
        var page = Pages.FirstOrDefault(p => p.Title == title);
        if (page is not null) Current = page;
    }
}
