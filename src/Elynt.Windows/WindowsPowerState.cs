using System.Runtime.InteropServices;
using Elynt.Core.Checks;

namespace Elynt.Windows;

/// <summary>
/// Where the PC's power comes from and how hard Windows saves it: the power source and battery saver from
/// GetSystemPowerStatus, the power mode from powrprof's overlay (as <see cref="WindowsPowerPlans"/> reads it), and the
/// active plan from PowerGetActiveScheme. Cheap enough to read every few seconds: no powercfg run. Only reads.
/// </summary>
public sealed partial class WindowsPowerState : IPowerState
{
    public PowerReading Read()
    {
        if (!GetSystemPowerStatus(out var status))
            throw new InvalidOperationException("Windows didn't say where the PC's power comes from.");
        // The overlay isn't documented by Microsoft: a PC that won't say has no mode rather than a wrong one.
        Guid? mode = PowerGetActualOverlayScheme(out var overlay) == 0 ? overlay : null;
        return new PowerReading(status.ACLineStatus == 0, status.SystemStatusFlag == 1, mode, ActivePlan());
    }

    private static unsafe Guid? ActivePlan()
    {
        Guid* plan = null;
        if (PowerGetActiveScheme(0, &plan) != 0 || plan == null)
            return null;
        try
        {
            return *plan;
        }
        finally
        {
            LocalFree((nint)plan);
        }
    }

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

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerGetActualOverlayScheme(out Guid overlay);

    [LibraryImport("powrprof.dll")]
    private static unsafe partial uint PowerGetActiveScheme(nint userRootPowerKey, Guid** activePolicy);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
