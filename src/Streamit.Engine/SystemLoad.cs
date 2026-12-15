using System.Globalization;

namespace Streamit.Engine;

/// <summary>
/// The machine's current load, as the operating system reports it.
/// </summary>
internal static class SystemLoad
{
    /// <summary>The 1-minute load average; null where the system doesn't report one.</summary>
    public static double? Read() =>
        OperatingSystem.IsLinux() && File.Exists("/proc/loadavg") ? Parse(File.ReadAllText("/proc/loadavg")) : null;

    /// <summary>The first of the load averages in /proc/loadavg's "0.41 0.27 0.19 …".</summary>
    public static double? Parse(string text) =>
        double.TryParse(text.Split(' ').FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var load) ? load : null;
}
