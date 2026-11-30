using System.Security.Principal;
using Microsoft.Win32;

namespace FlottPC.Core.Infrastructure;

public static class SystemInfo
{
    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static string WindowsDirectory => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public static string SystemDrive => Path.GetPathRoot(WindowsDirectory) ?? @"C:\";

    public static TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

    public static string WindowsVersionText
    {
        get
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                var name = key?.GetValue("ProductName") as string ?? "Windows";
                var display = key?.GetValue("DisplayVersion") as string;
                var build = Environment.OSVersion.Version.Build;
                // ProductName meldet auf Windows 11 aus Kompatibilitätsgründen „Windows 10“.
                if (build >= 22000) name = name.Replace("Windows 10", "Windows 11");
                return display is null ? $"{name} (Build {build})" : $"{name} {display} (Build {build})";
            }
            catch
            {
                return Environment.OSVersion.VersionString;
            }
        }
    }
}

public static class ByteFormat
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Format(long bytes)
    {
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {Units[unit]}";
    }
}
