using System.Management;
using FlottPC.Core.Infrastructure;

namespace FlottPC.Core.Drives;

public enum MediaKind { Unbekannt, Hdd, Ssd }

public sealed class DriveData
{
    public required string Letter { get; init; }          // "C:"
    public string Label { get; init; } = "";
    public MediaKind Media { get; init; }
    public string HealthText { get; init; } = "";
    public long TotalBytes { get; init; }
    public long FreeBytes { get; init; }

    public double UsedPercent => TotalBytes == 0 ? 0 : 100.0 * (TotalBytes - FreeBytes) / TotalBytes;
    public string MediaText => Media switch
    {
        MediaKind.Ssd => "SSD",
        MediaKind.Hdd => "Festplatte (HDD)",
        _ => "Unbekannt",
    };
}

public static class DriveService
{
    public static Task<List<DriveData>> GetDrivesAsync() => Task.Run(() =>
    {
        var media = ReadMediaTypes();
        var list = new List<DriveData>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
            var letter = drive.Name[..2];
            media.TryGetValue(char.ToUpperInvariant(letter[0]), out var info);
            list.Add(new DriveData
            {
                Letter = letter,
                Label = drive.VolumeLabel,
                Media = info.Media,
                HealthText = info.Health,
                TotalBytes = drive.TotalSize,
                FreeBytes = drive.AvailableFreeSpace,
            });
        }
        return list;
    });

    /// <summary>Fragmentierung in Prozent (nur sinnvoll bei HDDs). Sprachunabhängig über WMI.</summary>
    public static Task<int?> AnalyzeFragmentationAsync(string letter, CancellationToken ct = default) => Task.Run(() =>
    {
        using var searcher = new ManagementObjectSearcher($"SELECT * FROM Win32_Volume WHERE DriveLetter = '{letter}'");
        foreach (ManagementObject volume in searcher.Get())
        {
            using (volume)
            {
                using var result = volume.InvokeMethod("DefragAnalysis", null, null);
                if (Convert.ToUInt32(result["ReturnValue"]) != 0) return (int?)null;
                if (result["DefragAnalysis"] is ManagementBaseObject analysis)
                    return Convert.ToInt32(analysis["TotalPercentFragmentation"]);
            }
        }
        return null;
    }, ct);

    /// <summary>
    /// Ruft die Windows-Laufwerksoptimierung auf. /O wählt automatisch das Richtige:
    /// Defragmentierung bei HDD, TRIM (Retrim) bei SSD – SSDs werden nie defragmentiert.
    /// </summary>
    public static Task<int> OptimizeAsync(string letter, IProgress<string> progress, CancellationToken ct) =>
        ProcessRunner.RunAsync(ProcessRunner.SystemExe("defrag.exe"), $"{letter} /O /U /V", progress, ct: ct);

    private static Dictionary<char, (MediaKind Media, string Health)> ReadMediaTypes()
    {
        var result = new Dictionary<char, (MediaKind, string)>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            var disks = new Dictionary<uint, (MediaKind, string)>();

            using (var physical = new ManagementObjectSearcher(scope,
                       new ObjectQuery("SELECT DeviceId, MediaType, HealthStatus FROM MSFT_PhysicalDisk")))
            {
                foreach (ManagementObject disk in physical.Get())
                {
                    using (disk)
                    {
                        if (!uint.TryParse(disk["DeviceId"]?.ToString(), out var id)) continue;
                        var media = Convert.ToUInt16(disk["MediaType"] ?? 0) switch
                        {
                            3 => MediaKind.Hdd,
                            4 => MediaKind.Ssd,
                            _ => MediaKind.Unbekannt,
                        };
                        disks[id] = (media, HealthText(Convert.ToUInt16(disk["HealthStatus"] ?? 5)));
                    }
                }
            }

            using var partitions = new ManagementObjectSearcher(scope,
                new ObjectQuery("SELECT DriveLetter, DiskNumber FROM MSFT_Partition"));
            foreach (ManagementObject partition in partitions.Get())
            {
                using (partition)
                {
                    var letter = Convert.ToChar(partition["DriveLetter"] ?? '\0');
                    if (letter == '\0') continue;
                    var diskNumber = Convert.ToUInt32(partition["DiskNumber"]);
                    if (disks.TryGetValue(diskNumber, out var info))
                        result[char.ToUpperInvariant(letter)] = info;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Laufwerkstyp nicht lesbar", ex);
        }
        return result;
    }

    public static string HealthText(ushort status) => status switch
    {
        0 => "In Ordnung",
        1 => "Warnung",
        2 => "Defekt",
        _ => "Unbekannt",
    };
}
