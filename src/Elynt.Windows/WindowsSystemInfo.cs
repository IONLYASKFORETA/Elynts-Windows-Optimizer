using System.Runtime.InteropServices;
using Elynt.Core;
using Elynt.Core.Setup;
using Elynt.Core.Tweaks;
using Microsoft.Win32;

namespace Elynt.Windows;

public sealed partial class WindowsSystemInfo : ISystemInfo
{
    private const string DisplayAdapterClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    public string OsBuild { get; } = ReadBuild();

    public WindowsEdition Edition { get; } = ReadEdition();

    public HardwareTraits Hardware { get; } = ReadHardware();

    public DateTimeOffset BootTime { get; } =
        DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>What <see cref="OsSupport"/> needs to decide whether the app may run here. Reads only.</summary>
    public static OsDescription Describe()
    {
        using var machine = Machine();
        using var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var build = int.TryParse(key?.GetValue("CurrentBuildNumber") as string, out var number) ? number : 0;
        // "Client" on desktop Windows; "Server" or "Server Core" on Windows Server.
        var installationType = key?.GetValue("InstallationType") as string ?? "";
        return new OsDescription(build, installationType.StartsWith("Server", StringComparison.OrdinalIgnoreCase));
    }

    private static RegistryKey Machine() => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    private static string ReadBuild()
    {
        using var machine = Machine();
        using var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        return $"{key?.GetValue("CurrentBuild")}.{key?.GetValue("UBR")}";
    }

    private static WindowsEdition ReadEdition()
    {
        using var machine = Machine();
        using var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        return (key?.GetValue("EditionID") as string) switch
        {
            "Core" or "CoreN" or "CoreSingleLanguage" or "CoreCountrySpecific" => WindowsEdition.Home,
            "Professional" or "ProfessionalN" or "ProfessionalWorkstation" or "ProfessionalWorkstationN" => WindowsEdition.Pro,
            "Education" or "EducationN" or "ProfessionalEducation" or "ProfessionalEducationN" => WindowsEdition.Education,
            "Enterprise" or "EnterpriseN" or "EnterpriseS" or "EnterpriseSN" => WindowsEdition.Enterprise,
            _ => WindowsEdition.Unknown,
        };
    }

    private static HardwareTraits ReadHardware()
    {
        var traits = HardwareTraits.None;
        using var machine = Machine();

        using (var cpu = machine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
        {
            traits |= (cpu?.GetValue("VendorIdentifier") as string) switch
            {
                "AuthenticAMD" => HardwareTraits.AmdCpu,
                "GenuineIntel" => HardwareTraits.IntelCpu,
                _ => HardwareTraits.None,
            };
            traits |= HardwareNames.FromCpuName((cpu?.GetValue("ProcessorNameString") as string) ?? "");
        }

        using (var adapters = machine.OpenSubKey(DisplayAdapterClass))
        {
            foreach (var name in adapters?.GetSubKeyNames() ?? [])
            {
                RegistryKey? adapter;
                try
                {
                    adapter = adapters!.OpenSubKey(name);
                }
                catch (System.Security.SecurityException)
                {
                    continue; // The "Properties" subkey is not readable; it is not an adapter anyway.
                }
                using (adapter)
                {
                    var device = (adapter?.GetValue("MatchingDeviceId") as string)?.ToUpperInvariant() ?? "";
                    traits |= HardwareNames.FromGpuName((adapter?.GetValue("DriverDesc") as string) ?? "");
                    if (device.Contains("VEN_10DE")) traits |= HardwareTraits.NvidiaGpu;
                    else if (device.Contains("VEN_1002")) traits |= HardwareTraits.AmdGpu;
                    else if (device.Contains("VEN_8086")) traits |= HardwareTraits.IntelGpu;
                }
            }
        }

        // A system battery means a laptop (or a tablet); 128 is "no system battery".
        if (GetSystemPowerStatus(out var power) && power.BatteryFlag != 128 && power.BatteryFlag != 255)
            traits |= HardwareTraits.Laptop;

        // Each of these only decides which tweaks fit, so one that can't be read leaves its trait off rather than
        // stopping the service.
        traits |= Try(ReadModel);
        traits |= Try(ReadMemory);
        traits |= Try(ReadGpuCount);
        traits |= Try(ReadMonitors);
        traits |= Try(ReadWifi);
        return traits;
    }

    /// <summary>A Wi-Fi adapter that is turned on, connected or not.</summary>
    private static HardwareTraits ReadWifi() =>
        System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Any(n => n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211)
            ? HardwareTraits.WifiAdapter
            : HardwareTraits.None;

    private static HardwareTraits Try(Func<HardwareTraits> read)
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return HardwareTraits.None;
        }
    }

    /// <summary>The PC's model as its firmware names it, for handhelds.</summary>
    private static HardwareTraits ReadModel()
    {
        using var machine = Machine();
        using var bios = machine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        string Read(string name) => bios?.GetValue(name) as string ?? "";
        return HardwareNames.FromSystemModel(Read("SystemManufacturer"), Read("SystemFamily"), Read("SystemProductName"));
    }

    /// <summary>The memory fitted, as firmware reports it (not what Windows can use, which is a little less).</summary>
    private static HardwareTraits ReadMemory() =>
        GetPhysicallyInstalledSystemMemory(out var kilobytes) ? HardwareNames.FromInstalledMemory((long)(kilobytes / 1024)) : HardwareTraits.None;

    private static readonly Guid DisplayClass = new("4d36e968-e325-11ce-bfc1-08002be10318");
    private static readonly Guid MonitorClass = new("4d36e96e-e325-11ce-bfc1-08002be10318");

    /// <summary>Two graphics devices or more plugged in now on PCI: integrated and dedicated graphics, or two cards.</summary>
    private static HardwareTraits ReadGpuCount() =>
        PresentDevices(DisplayClass, "PCI", (_, _) => HardwareTraits.MultipleGpus).Count >= 2 ? HardwareTraits.MultipleGpus : HardwareTraits.None;

    /// <summary>What each monitor plugged in now says it can do, from the EDID Windows saved for it.</summary>
    private static HardwareTraits ReadMonitors() =>
        PresentDevices(MonitorClass, null, (set, info) =>
        {
            var handle = SetupDiOpenDevRegKey(set, ref info, DicsFlagGlobal, 0, DiregDev, KeyRead);
            if (handle.IsInvalid)
                return HardwareTraits.None;
            using var key = RegistryKey.FromHandle(handle);
            return key.GetValue("EDID") is byte[] edid ? HardwareNames.FromEdid(edid) : HardwareTraits.None;
        }).Aggregate(HardwareTraits.None, (all, traits) => all | traits);

    /// <summary>Reads something from each device of a setup class that is present now (not a leftover driver).</summary>
    private static List<HardwareTraits> PresentDevices(Guid deviceClass, string? enumerator, Func<IntPtr, DeviceInfoData, HardwareTraits> read)
    {
        var found = new List<HardwareTraits>();
        var set = SetupDiGetClassDevs(ref deviceClass, enumerator, IntPtr.Zero, DigcfPresent);
        if (set == IntPtr.Zero || set == new IntPtr(-1))
            return found;
        try
        {
            var info = new DeviceInfoData { Size = (uint)Marshal.SizeOf<DeviceInfoData>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref info); i++)
                found.Add(read(set, info));
            return found;
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
    }

    private const uint DigcfPresent = 0x2;
    private const uint DicsFlagGlobal = 0x1;
    private const uint DiregDev = 0x1;
    private const int KeyRead = 0x20019;

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfoData
    {
        public uint Size;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string? enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DeviceInfoData info);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeRegistryHandle SetupDiOpenDevRegKey(
        IntPtr set, ref DeviceInfoData info, uint scope, uint hwProfile, uint keyType, int samDesired);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus status);
}
