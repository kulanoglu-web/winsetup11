using System.Windows;

namespace FlottPC.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        FitToScreen();
    }

    /// <summary>
    /// Auf kleinen Bildschirmen (z. B. 1366×768 mit 125 % Skalierung) wäre das Fenster sonst
    /// höher als der Bildschirm – dann liegt die Titelleiste mit dem X außerhalb.
    /// </summary>
    private void FitToScreen()
    {
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);

        if (Width >= area.Width - 40 || Height >= area.Height - 40)
        {
            WindowState = WindowState.Maximized; // Titelleiste ist dann garantiert sichtbar
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Top + (area.Height - Height) / 2;
        }
    }

    private void OnExitClick(object sender, RoutedEventArgs e) => Close();
}
