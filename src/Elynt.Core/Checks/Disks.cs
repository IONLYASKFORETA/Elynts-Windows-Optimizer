namespace Elynt.Core.Checks;

/// <summary>What kind of drive a volume is on.</summary>
public enum DriveMedia
{
    /// <summary>Windows couldn't say (some USB boxes, RAID, a volume over several disks).</summary>
    Unknown,
    Ssd,
    HardDrive,
}

/// <summary>A fixed volume: where it is mounted, its space and the kind of drive under it.</summary>
/// <param name="Root">Where it is mounted, e.g. "D:\".</param>
/// <param name="HoldsWindows">Windows is installed on it.</param>
public sealed record Volume(string Root, long FreeBytes, long TotalBytes, DriveMedia Media, bool HoldsWindows = false);

/// <summary>The PC's fixed drives, read by the service.</summary>
public interface IDisks
{
    /// <summary>Every fixed volume that is ready.</summary>
    IReadOnlyList<Volume> Volumes();
}
