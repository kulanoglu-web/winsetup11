using System.Windows;

namespace FlottPC.App;

public static class Dialogs
{
    private const string Caption = "FlottPC";

    public static bool Confirm(string message) =>
        MessageBox.Show(Owner, message, Caption, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    public static void Info(string message) =>
        MessageBox.Show(Owner, message, Caption, MessageBoxButton.OK, MessageBoxImage.Information);

    public static void Error(string message) =>
        MessageBox.Show(Owner, message, Caption, MessageBoxButton.OK, MessageBoxImage.Warning);

    private static Window Owner => Application.Current.MainWindow;
}
