namespace FlottPC.Core.Cleaning;

/// <summary>
/// Alle Bereiche, die FlottPC bereinigen kann. Bewusst nur Caches und Wegwerfdaten –
/// keine Cookies, Verläufe, Passwörter oder Registry-Einträge.
/// </summary>
public static class CleanerCatalog
{
    private const string Windows = "Windows";
    private const string Browser = "Browser-Caches";

    public static IReadOnlyList<CleanTarget> Create()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        return
        [
            new FolderCleanTarget
            {
                Id = "user-temp", Category = Windows, Name = "Temporäre Dateien (Benutzer)",
                Description = "Reste von Installationen und Programmen. Nur Dateien älter als 24 Stunden.",
                Folders = () => [Path.GetTempPath()],
                MinAge = TimeSpan.FromHours(24),
            },
            new FolderCleanTarget
            {
                Id = "windows-temp", Category = Windows, Name = "Temporäre Dateien (Windows)",
                Description = "Systemweiter Temp-Ordner. Nur Dateien älter als 24 Stunden.",
                Folders = () => [Path.Combine(win, "Temp")],
                MinAge = TimeSpan.FromHours(24),
            },
            new RecycleBinCleanTarget
            {
                Id = "recycle-bin", Category = Windows, Name = "Papierkorb",
                Description = "Gelöschte Dateien endgültig entfernen.",
            },
            new FolderCleanTarget
            {
                Id = "wu-download", Category = Windows, Name = "Windows-Update-Downloads",
                Description = "Bereits installierte Update-Pakete. Windows lädt sie bei Bedarf neu.",
                Folders = () => [Path.Combine(win, "SoftwareDistribution", "Download")],
                MinAge = TimeSpan.FromDays(3),
            },
            new FolderCleanTarget
            {
                Id = "delivery-optimization", Category = Windows, Name = "Übermittlungsoptimierung",
                Description = "Zwischenspeicher, mit dem Windows Updates an andere PCs verteilt.",
                Folders = () => [Path.Combine(win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")],
            },
            new FolderCleanTarget
            {
                Id = "wer", Category = Windows, Name = "Fehlerberichte",
                Description = "Gesammelte Absturzberichte von Windows und Programmen.",
                Folders = () =>
                [
                    Path.Combine(programData, @"Microsoft\Windows\WER\ReportArchive"),
                    Path.Combine(programData, @"Microsoft\Windows\WER\ReportQueue"),
                    Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"),
                    Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue"),
                    Path.Combine(local, "CrashDumps"),
                ],
            },
            new FolderCleanTarget
            {
                Id = "minidump", Category = Windows, Name = "Speicherabbilder nach Bluescreens",
                Description = "Nur nötig, wenn Abstürze noch untersucht werden sollen.",
                Folders = () => [Path.Combine(win, "Minidump"), win],
                Patterns = ["*.dmp"],
                Recursive = false,
                RemoveEmptyFolders = false,
                SelectedByDefault = false,
            },
            new FolderCleanTarget
            {
                Id = "thumbcache", Category = Windows, Name = "Miniaturansichten-Cache",
                Description = "Vorschaubilder im Explorer. Werden neu erstellt (Explorer kann kurz langsamer sein).",
                Folders = () => [Path.Combine(local, @"Microsoft\Windows\Explorer")],
                Patterns = ["thumbcache_*.db"],
                Recursive = false,
                RemoveEmptyFolders = false,
                SelectedByDefault = false,
            },
            new FolderCleanTarget
            {
                Id = "windows-logs", Category = Windows, Name = "Alte Windows-Protokolle",
                Description = "Protokolldateien älter als 14 Tage.",
                Folders = () => [Path.Combine(win, @"Logs\CBS"), Path.Combine(win, @"Logs\DISM"), Path.Combine(win, @"Logs\MoSetup")],
                Patterns = ["*.log", "*.cab"],
                MinAge = TimeSpan.FromDays(14),
            },

            ChromiumCache("chrome", "Google Chrome", Path.Combine(local, @"Google\Chrome\User Data"), "chrome"),
            ChromiumCache("edge", "Microsoft Edge", Path.Combine(local, @"Microsoft\Edge\User Data"), "msedge"),
            ChromiumCache("brave", "Brave", Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"), "brave"),
            ChromiumCache("opera", "Opera", Path.Combine(local, @"Opera Software\Opera Stable"), "opera", singleProfile: true),
            new FolderCleanTarget
            {
                Id = "firefox", Category = Browser, Name = "Mozilla Firefox",
                Description = "Nur der Cache. Cookies, Verlauf und Passwörter bleiben.",
                Folders = () => SubFolders(Path.Combine(local, @"Mozilla\Firefox\Profiles"), "cache2", "startupCache", "thumbnails"),
                BlockingProcesses = ["firefox"],
            },
        ];
    }

    private static FolderCleanTarget ChromiumCache(string id, string name, string userData, string process, bool singleProfile = false) => new()
    {
        Id = id,
        Category = Browser,
        Name = name,
        Description = "Nur der Cache. Cookies, Verlauf und Passwörter bleiben.",
        BlockingProcesses = [process],
        Folders = () =>
        {
            var result = new List<string>
            {
                Path.Combine(userData, "ShaderCache"),
                Path.Combine(userData, "GrShaderCache"),
            };
            List<string> profiles = singleProfile
                ? new List<string> { userData }
                : Directory.Exists(userData)
                    ? Directory.EnumerateDirectories(userData)
                        .Where(p => Path.GetFileName(p) is "Default" || Path.GetFileName(p).StartsWith("Profile ", StringComparison.Ordinal))
                        .ToList()
                    : new List<string>();
            foreach (var profile in profiles)
            {
                result.Add(Path.Combine(profile, "Cache"));
                result.Add(Path.Combine(profile, "Code Cache"));
                result.Add(Path.Combine(profile, "GPUCache"));
                result.Add(Path.Combine(profile, @"Service Worker\CacheStorage"));
            }
            return result;
        },
    };

    private static IEnumerable<string> SubFolders(string parent, params string[] names)
    {
        if (!Directory.Exists(parent)) yield break;
        foreach (var profile in Directory.EnumerateDirectories(parent))
        foreach (var name in names)
            yield return Path.Combine(profile, name);
    }
}
