using System.Diagnostics;
using System.Runtime.InteropServices;
using FlottPC.Core.Infrastructure;

namespace FlottPC.Core.Cleaning;

public sealed record CleanScanResult(long Bytes, int Files);

public sealed record CleanResult(long FreedBytes, int Deleted, int Skipped);

/// <summary>Ein Bereich, der bereinigt werden kann (z. B. „Temporäre Dateien“).</summary>
public abstract class CleanTarget
{
    public required string Id { get; init; }
    public required string Category { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public bool SelectedByDefault { get; init; } = true;

    /// <summary>Prozesse, die laufen dürfen nicht (z. B. Browser während der Cache-Bereinigung).</summary>
    public string[] BlockingProcesses { get; init; } = [];

    public abstract Task<CleanScanResult> ScanAsync(CancellationToken ct);
    public abstract Task<CleanResult> CleanAsync(CancellationToken ct);

    public string? FindRunningBlocker()
    {
        foreach (var name in BlockingProcesses)
        {
            var processes = Process.GetProcessesByName(name);
            var running = processes.Length > 0;
            foreach (var p in processes) p.Dispose();
            if (running) return name;
        }
        return null;
    }
}

/// <summary>Löscht Dateien in Ordnern. Verknüpfungen/Junctions werden nie verfolgt.</summary>
public sealed class FolderCleanTarget : CleanTarget
{
    public required Func<IEnumerable<string>> Folders { get; init; }
    public string[] Patterns { get; init; } = ["*"];
    public bool Recursive { get; init; } = true;

    /// <summary>Nur Dateien, die älter sind (schützt gerade laufende Installationen).</summary>
    public TimeSpan MinAge { get; init; } = TimeSpan.Zero;

    public bool RemoveEmptyFolders { get; init; } = true;

    public override Task<CleanScanResult> ScanAsync(CancellationToken ct) => Task.Run(() =>
    {
        long bytes = 0;
        var count = 0;
        foreach (var file in EnumerateFiles(ct))
        {
            try { bytes += file.Length; count++; } catch { /* verschwunden */ }
        }
        return new CleanScanResult(bytes, count);
    }, ct);

    public override Task<CleanResult> CleanAsync(CancellationToken ct) => Task.Run(() =>
    {
        long freed = 0;
        int deleted = 0, skipped = 0;

        foreach (var file in EnumerateFiles(ct).ToList())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var length = file.Length;
                if (file.IsReadOnly) file.IsReadOnly = false;
                file.Delete();
                freed += length;
                deleted++;
            }
            catch
            {
                skipped++; // gesperrt oder keine Rechte – einfach überspringen
            }
        }

        if (RemoveEmptyFolders && Recursive)
        {
            foreach (var folder in SafeFolders())
                DeleteEmptySubfolders(folder);
        }

        Log.Info($"Bereinigt {Id}: {deleted} Dateien, {ByteFormat.Format(freed)}, {skipped} übersprungen");
        return new CleanResult(freed, deleted, skipped);
    }, ct);

    private IEnumerable<string> SafeFolders() =>
        Folders()
            .Select(f => { try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(f)); } catch { return null; } })
            // Ein ganzer Ordner (rekursiv oder „*“) darf nie ein geschützter Ordner sein.
            // Gezielte Muster wie „*.dmp“ ohne Unterordner sind auch dort erlaubt.
            .Where(f => f is not null && Directory.Exists(f) &&
                        (!(Recursive || Patterns.Contains("*")) || SafetyGuard.IsAllowed(f)))
            .Select(f => f!)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private IEnumerable<FileInfo> EnumerateFiles(CancellationToken ct)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = Recursive,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint, // keine Junctions/Symlinks verfolgen
            MatchCasing = MatchCasing.CaseInsensitive,
        };
        var cutoff = DateTime.UtcNow - MinAge;

        foreach (var folder in SafeFolders())
        foreach (var pattern in Patterns)
        {
            IEnumerator<FileInfo> enumerator;
            try { enumerator = new DirectoryInfo(folder).EnumerateFiles(pattern, options).GetEnumerator(); }
            catch { continue; }

            using (enumerator)
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    FileInfo file;
                    try
                    {
                        if (!enumerator.MoveNext()) break;
                        file = enumerator.Current;
                    }
                    catch
                    {
                        break;
                    }

                    if (MinAge > TimeSpan.Zero && file.LastWriteTimeUtc > cutoff) continue;
                    yield return file;
                }
            }
        }
    }

    private static void DeleteEmptySubfolders(string root)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        try
        {
            // tiefste Ordner zuerst
            foreach (var dir in Directory.EnumerateDirectories(root, "*", options).OrderByDescending(d => d.Length))
            {
                try { Directory.Delete(dir, recursive: false); } catch { /* nicht leer oder gesperrt */ }
            }
        }
        catch { /* ignorieren */ }
    }
}

/// <summary>Papierkorb über die Shell-API leeren.</summary>
public sealed class RecycleBinCleanTarget : CleanTarget
{
    public override Task<CleanScanResult> ScanAsync(CancellationToken ct) => Task.Run(() =>
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        var hr = SHQueryRecycleBin(null, ref info);
        return hr == 0 ? new CleanScanResult(info.i64Size, (int)info.i64NumItems) : new CleanScanResult(0, 0);
    }, ct);

    public override async Task<CleanResult> CleanAsync(CancellationToken ct)
    {
        var before = await ScanAsync(ct);
        if (before.Files == 0) return new CleanResult(0, 0, 0);
        var hr = await Task.Run(() => SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND), ct);
        Log.Info($"Papierkorb geleert (HRESULT {hr:X})");
        return hr == 0 ? new CleanResult(before.Bytes, before.Files, 0) : new CleanResult(0, 0, before.Files);
    }

    private const uint SHERB_NOCONFIRMATION = 0x1, SHERB_NOPROGRESSUI = 0x2, SHERB_NOSOUND = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);
}

/// <summary>Letzte Sicherung gegen Programmierfehler: diese Ordner werden nie als Ganzes geleert.</summary>
public static class SafetyGuard
{
    public static bool IsAllowed(string fullPath)
    {
        var path = fullPath.TrimEnd('\\');
        var root = (Path.GetPathRoot(path) ?? "").TrimEnd('\\');
        if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) return false;

        string[] forbidden =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        ];

        return !forbidden.Any(f => !string.IsNullOrEmpty(f) &&
                                   string.Equals(path, f.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
    }
}
