using System.Collections.ObjectModel;
using FlottPC.Core.Repair;

namespace FlottPC.App.ViewModels;

public sealed class FindingViewModel
{
    public FindingViewModel(Finding finding, RepairViewModel owner)
    {
        Finding = finding;
        FixCommand = new AsyncCommand(() => owner.FixAsync(this));
    }

    public Finding Finding { get; }
    public string Title => Finding.Title;
    public string Detail => Finding.Detail;
    public string SeverityText => Finding.Severity.ToString();
    public string? FixLabel => Finding.FixLabel;
    public bool HasFix => Finding.FixLabel is not null;
    public AsyncCommand FixCommand { get; }
}

public sealed class RepairViewModel : PageViewModel
{
    private readonly Action<string> _navigate;
    private bool _hasRun;

    public RepairViewModel(Action<string> navigate) : base("Reparatur", "")
    {
        _navigate = navigate;
        DiagnoseCommand = new AsyncCommand(DiagnoseAsync);
        RunToolCommand = new AsyncCommand(p => RunToolAsync((RepairTool)p!));
    }

    public ObservableCollection<FindingViewModel> Findings { get; } = [];
    public IReadOnlyList<RepairTool> Tools => RepairService.Tools;
    public AsyncCommand DiagnoseCommand { get; }
    public AsyncCommand RunToolCommand { get; }

    public int ProblemCount => Findings.Count(f => f.Finding.Severity is Severity.Warnung or Severity.Problem);
    public string SummaryText => !_hasRun ? "Noch nicht geprüft."
        : ProblemCount == 0 ? "Keine Probleme gefunden."
        : $"{ProblemCount} Problem(e) gefunden.";

    public Task DiagnoseAsync() => RunBusyAsync("Prüfe Windows …", async _ =>
    {
        var findings = await DiagnosticsService.RunAsync();
        Findings.Clear();
        foreach (var f in findings) Findings.Add(new FindingViewModel(f, this));
        _hasRun = true;
        OnPropertyChanged(nameof(ProblemCount));
        OnPropertyChanged(nameof(SummaryText));
        StatusText = SummaryText;
    });

    internal async Task FixAsync(FindingViewModel item)
    {
        if (item.Finding.Fix is null)
        {
            if (item.Finding.RelatedPage is not null) _navigate(item.Finding.RelatedPage);
            return;
        }

        await RunBusyAsync($"{item.FixLabel} …", async _ =>
        {
            await item.Finding.Fix(LogProgress);
            AppendLog($"Behoben: {item.Title}");
        });
        await DiagnoseAsync();
    }

    private async Task RunToolAsync(RepairTool tool)
    {
        var text = $"„{tool.Name}“ starten?\n\n{tool.Description}\n\nDauer: {tool.Duration}";
        if (tool.NeedsReboot) text += "\nDanach ist ein Neustart nötig.";
        if (!Dialogs.Confirm(text)) return;

        await RunBusyAsync($"{tool.Name} läuft …", async ct =>
        {
            var ok = await RepairService.RunAsync(tool, LogProgress, ct);
            StatusText = ok ? $"{tool.Name}: fertig." : $"{tool.Name}: fertig mit Warnungen – siehe Protokoll.";
        });
    }
}
