using System.Management;
using Elynt.Core.Checks;

namespace Elynt.Windows;

/// <summary>
/// The PC's fixed drives for the PC checks: free space as Windows reports it, and each drive letter's kind of drive
/// from the Storage service's classes (its partition's disk, then that disk's media type). Reads only.
/// </summary>
public sealed class WindowsDisks : IDisks
{
    private const string StorageNamespace = @"\\.\root\Microsoft\Windows\Storage";

    public IReadOnlyList<Volume> Volumes()
    {
        var windows = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "";
        var media = MediaByDriveLetter();
        return DriveInfo.GetDrives()
            .Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady)
            .Select(drive => new Volume(
                drive.RootDirectory.FullName,
                drive.TotalFreeSpace,
                drive.TotalSize,
                media.GetValueOrDefault(char.ToUpperInvariant(drive.Name[0]), DriveMedia.Unknown),
                string.Equals(drive.RootDirectory.FullName, windows, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    /// <summary>
    /// Each drive letter's kind of drive. A letter over disks of different kinds, or on a disk Windows can't name (some
    /// USB boxes, RAID, Storage Spaces), is unknown, and so is every letter when the Storage service can't be asked.
    /// </summary>
    private static Dictionary<char, DriveMedia> MediaByDriveLetter()
    {
        try
        {
            var scope = new ManagementScope(StorageNamespace);
            var disks = new Dictionary<string, DriveMedia>();
            using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, MediaType FROM MSFT_PhysicalDisk")))
            using (var results = searcher.Get())
            {
                foreach (var disk in results.Cast<ManagementObject>())
                {
                    using (disk)
                    {
                        // 3 is a hard drive, 4 an SSD, 5 storage-class memory; 0 is "unspecified".
                        disks[disk["DeviceId"]?.ToString() ?? ""] = Convert.ToInt32(disk["MediaType"] ?? 0) switch
                        {
                            3 => DriveMedia.HardDrive,
                            4 or 5 => DriveMedia.Ssd,
                            _ => DriveMedia.Unknown,
                        };
                    }
                }
            }

            var letters = new Dictionary<char, HashSet<DriveMedia>>();
            using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DriveLetter, DiskNumber FROM MSFT_Partition")))
            using (var results = searcher.Get())
            {
                foreach (var partition in results.Cast<ManagementObject>())
                {
                    using (partition)
                    {
                        var letter = char.ToUpperInvariant(Convert.ToChar(partition["DriveLetter"] ?? '\0'));
                        if (!char.IsAsciiLetter(letter))
                            continue;
                        var media = disks.GetValueOrDefault(partition["DiskNumber"]?.ToString() ?? "", DriveMedia.Unknown);
                        if (!letters.TryGetValue(letter, out var kinds))
                            letters[letter] = kinds = [];
                        kinds.Add(media);
                    }
                }
            }
            return letters.ToDictionary(pair => pair.Key, pair => pair.Value.Count == 1 ? pair.Value.First() : DriveMedia.Unknown);
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
