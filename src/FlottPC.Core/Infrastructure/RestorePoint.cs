using System.Management;

namespace FlottPC.Core.Infrastructure;

/// <summary>
/// Erstellt vor der ersten Systemänderung einer Sitzung einen Windows-Wiederherstellungspunkt.
/// Windows erlaubt standardmäßig nur einen Punkt pro 24 Stunden; ein „zu früher“ Aufruf ist kein Fehler.
/// </summary>
public static class RestorePoint
{
    private static bool _createdThisSession;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static bool Enabled { get; set; } = true;

    public static async Task EnsureAsync(string description, IProgress<string>? progress = null)
    {
        if (!Enabled || _createdThisSession) return;

        await Gate.WaitAsync();
        try
        {
            if (_createdThisSession) return;
            progress?.Report("Erstelle Wiederherstellungspunkt …");

            var rc = await Task.Run(() =>
            {
                using var cls = new ManagementClass(
                    new ManagementScope(@"\\.\root\default"), new ManagementPath("SystemRestore"), null);
                using var args = cls.GetMethodParameters("CreateRestorePoint");
                args["Description"] = $"FlottPC: {description}";
                args["RestorePointType"] = 12; // MODIFY_SETTINGS
                args["EventType"] = 100;       // BEGIN_SYSTEM_CHANGE
                using var result = cls.InvokeMethod("CreateRestorePoint", args, null);
                return Convert.ToUInt32(result?["ReturnValue"] ?? 1u);
            });

            _createdThisSession = true;
            if (rc == 0)
            {
                progress?.Report("Wiederherstellungspunkt erstellt.");
                Log.Info("Wiederherstellungspunkt erstellt.");
            }
            else
            {
                progress?.Report($"Kein Wiederherstellungspunkt möglich (Code {rc}). Ist der Computerschutz für Laufwerk C: eingeschaltet?");
                Log.Warn($"CreateRestorePoint lieferte {rc}");
            }
        }
        catch (Exception ex)
        {
            _createdThisSession = true; // nicht bei jeder Aktion erneut versuchen
            progress?.Report("Wiederherstellungspunkt konnte nicht erstellt werden: " + ex.Message);
            Log.Error("Wiederherstellungspunkt fehlgeschlagen", ex);
        }
        finally
        {
            Gate.Release();
        }
    }
}
