using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Options;

namespace OpsBot.Services;

/// <summary>The free space of a file system: <paramref name="Path"/> is a directory on it.</summary>
internal sealed record DiskUsage(string Path, long Free, long Total);

/// <summary>The numbers of the button «Статистика»: the uptime of the server and of the bot, the free space of the disks.</summary>
internal interface IHostStats
{
    TimeSpan ServerUptime();

    TimeSpan BotUptime();

    IReadOnlyList<DiskUsage> Disks();
}

internal sealed class HostStats(IOptions<OpsOptions> options, TimeProvider time) : IHostStats
{
    private const string ProcUptime = "/proc/uptime";

    /// <summary>Linux: the first number of /proc/uptime. Another system: the time since the start of the system.</summary>
    public TimeSpan ServerUptime()
    {
        try
        {
            if (File.Exists(ProcUptime) && TryParseUptime(File.ReadAllText(ProcUptime), out var uptime))
            {
                return uptime;
            }
        }
        catch (IOException)
        {
            // The system gives the number in another way.
        }

        return TimeSpan.FromMilliseconds(Environment.TickCount64);
    }

    public TimeSpan BotUptime()
    {
        using var process = Process.GetCurrentProcess();
        return time.GetUtcNow() - process.StartTime.ToUniversalTime();
    }

    /// <summary>The file system of the services (<see cref="OpsOptions.ServicesRoot"/>) and the root file system, once for each.</summary>
    public IReadOnlyList<DiskUsage> Disks()
    {
        var disks = new List<DiskUsage>();
        foreach (var path in new[] { options.Value.ServicesRoot, "/" }.Distinct())
        {
            try
            {
                var drive = new DriveInfo(path);
                if (drive.IsReady && !disks.Any(d => d.Total == drive.TotalSize && d.Free == drive.AvailableFreeSpace))
                {
                    disks.Add(new DiskUsage(path, drive.AvailableFreeSpace, drive.TotalSize));
                }
            }
            catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
            {
                // The path is not a drive on this system.
            }
        }

        return disks;
    }

    /// <summary>"12345.67 2345.12": the seconds since the start, the seconds of the idle time.</summary>
    internal static bool TryParseUptime(string text, out TimeSpan uptime)
    {
        uptime = default;
        var first = text.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (!double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || seconds < 0)
        {
            return false;
        }

        uptime = TimeSpan.FromSeconds(seconds);
        return true;
    }
}
