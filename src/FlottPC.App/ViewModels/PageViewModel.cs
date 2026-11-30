using System.Text;
using FlottPC.Core.Infrastructure;

namespace FlottPC.App.ViewModels;

/// <summary>Basis für jede Seite: Titel, Icon, Beschäftigt-Status, Protokoll, Abbrechen.</summary>
public abstract class PageViewModel : ObservableObject
{
    private const int MaxLogLength = 200_000;
    private readonly StringBuilder _log = new();
    private CancellationTokenSource? _cts;
    private bool _isBusy;
    private string _statusText = "";

    protected PageViewModel(string title, string glyph)
    {
        Title = title;
        Glyph = glyph;
        // Progress<T> merkt sich den UI-Thread, auf dem es erzeugt wird.
        LogProgress = new Progress<string>(AppendLog);
        CancelCommand = new RelayCommand(() => _cts?.Cancel());
    }

    public string Title { get; }
    public string Glyph { get; }
    public RelayCommand CancelCommand { get; }
    protected IProgress<string> LogProgress { get; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value)) OnPropertyChanged(nameof(IsNotBusy));
        }
    }

    public bool IsNotBusy => !IsBusy;

    public string StatusText
    {
        get => _statusText;
        protected set => Set(ref _statusText, value);
    }

    public string LogText => _log.ToString();

    public void AppendLog(string line)
    {
        _log.Append('[').Append(DateTime.Now.ToString("HH:mm:ss")).Append("] ").AppendLine(line);
        if (_log.Length > MaxLogLength) _log.Remove(0, _log.Length - MaxLogLength);
        OnPropertyChanged(nameof(LogText));
    }

    /// <summary>Führt Arbeit aus, sperrt dabei die Seite und fängt Fehler ab.</summary>
    protected async Task RunBusyAsync(string status, Func<CancellationToken, Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = status;
        _cts = new CancellationTokenSource();
        try
        {
            await work(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Abgebrochen.";
            AppendLog("Abgebrochen.");
        }
        catch (Exception ex)
        {
            Log.Error($"{Title}: {status}", ex);
            StatusText = "Fehler: " + ex.Message;
            AppendLog("Fehler: " + ex.Message);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            if (StatusText == status) StatusText = "Fertig.";
            IsBusy = false;
        }
    }

    /// <summary>Wird beim ersten Öffnen der Seite aufgerufen.</summary>
    public virtual Task OnFirstShowAsync() => Task.CompletedTask;

    internal bool WasShown { get; set; }
}
