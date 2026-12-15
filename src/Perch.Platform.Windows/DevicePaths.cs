using System.Runtime.InteropServices;
using System.Text;

namespace Perch.Platform.Windows;

/// <summary>Kernel paths (<c>\Device\HarddiskVolume3\Windows\…</c>) back to drive paths (<c>C:\Windows\…</c>), for
/// the APIs that answer in the former: a mapped view's file, a process's image.</summary>
internal static class DevicePaths
{
    /// <summary>Each drive letter's device ("\Device\HarddiskVolume3" → "C:"). Read fresh per call: drives come and go.</summary>
    public static Dictionary<string, string> Map()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var drive in Environment.GetLogicalDrives())
        {
            string letter = drive.TrimEnd('\\');
            var sb = new StringBuilder(512);
            if (QueryDosDeviceW(letter, sb, sb.Capacity) != 0) map[sb.ToString()] = letter;
        }
        return map;
    }

    /// <summary><paramref name="path"/> with its device prefix replaced by its drive letter; unchanged when no drive
    /// matches (a network share, a volume without a letter).</summary>
    public static string ToDrivePath(string path, Dictionary<string, string> map)
    {
        foreach (var (device, drive) in map)
            if (path.StartsWith(device + "\\", StringComparison.OrdinalIgnoreCase))
                return drive + path[device.Length..];
        return path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int QueryDosDeviceW(string deviceName, StringBuilder target, int max);
}
