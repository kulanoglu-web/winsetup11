using System.Windows;
using System.Windows.Threading;
using FlottPC.Core.Infrastructure;

namespace FlottPC.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandled;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unbeobachtete Ausnahme", args.Exception);
            args.SetObserved();
        };
        Log.Info($"FlottPC gestartet auf {SystemInfo.WindowsVersionText}, Admin: {SystemInfo.IsAdministrator()}");
        base.OnStartup(e);
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unbehandelte Ausnahme", e.Exception);
        MessageBox.Show(
            "Ein unerwarteter Fehler ist aufgetreten:\n\n" + e.Exception.Message +
            $"\n\nDetails stehen im Protokoll:\n{Log.Folder}",
            "FlottPC", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
