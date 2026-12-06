using System.Text.RegularExpressions;
using Elynt.Core.Power;

namespace Elynt.Windows;

/// <summary>Power plans through powercfg. Only the GUIDs in its output are read, so the language doesn't matter.</summary>
public sealed partial class WindowsPowerPlans : IPowerPlans
{
    public Guid GetActive() =>
        Guid.Parse(PlanGuid().Match(CommandLine.Run("powercfg.exe", "/getactivescheme")).Value);

    public void SetActive(Guid plan) => CommandLine.Run("powercfg.exe", "/setactive", plan.ToString());

    public bool Exists(Guid plan) =>
        PlanGuid().Matches(CommandLine.Run("powercfg.exe", "/list")).Any(m => Guid.Parse(m.Value) == plan);

    public void Duplicate(Guid source, Guid newPlan) =>
        CommandLine.Run("powercfg.exe", "/duplicatescheme", source.ToString(), newPlan.ToString());

    public void Delete(Guid plan) => CommandLine.Run("powercfg.exe", "/delete", plan.ToString());

    /// <summary>
    /// Reads the value with powercfg /qh, which also shows hidden settings such as CPMINCORES. The output's labels are
    /// translated, so only its hex numbers are read: the last two are the current plugged-in and battery values.
    /// </summary>
    public uint GetSetting(Guid plan, Guid subgroup, Guid setting, PowerSource source)
    {
        var output = CommandLine.Run("powercfg.exe", "/qh", plan.ToString(), subgroup.ToString(), setting.ToString());
        var numbers = HexNumber().Matches(output);
        if (numbers.Count < 2)
            throw new InvalidOperationException($"powercfg didn't show power setting {setting} on plan {plan}.");
        var current = numbers[numbers.Count - (source == PowerSource.Ac ? 2 : 1)].Value;
        return Convert.ToUInt32(current[2..], 16);
    }

    public void SetSetting(Guid plan, Guid subgroup, Guid setting, PowerSource source, uint value)
    {
        var command = source == PowerSource.Ac ? "/setacvalueindex" : "/setdcvalueindex";
        CommandLine.Run("powercfg.exe", command, plan.ToString(), subgroup.ToString(), setting.ToString(), value.ToString());
        // Changes to the active plan only take effect once it is made active again.
        if (GetActive() == plan)
            SetActive(plan);
    }

    /// <summary>Where Windows keeps the power slider's position for each power source (not documented by Microsoft).</summary>
    private const string PowerSchemes = @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";

    private static string ModeValue(PowerSource source) =>
        source == PowerSource.Ac ? "ActiveOverlayAcPowerScheme" : "ActiveOverlayDcPowerScheme";

    /// <summary>
    /// The current power source's mode comes from powrprof's PowerGetActualOverlayScheme, the other one's from the
    /// registry value Windows keeps it in. Neither is documented by Microsoft: checked on a real PC before stable.
    /// </summary>
    public Guid GetMode(PowerSource source)
    {
        if (source == CurrentSource())
        {
            var error = PowerGetActualOverlayScheme(out var mode);
            if (error != 0)
                throw new InvalidOperationException($"Windows didn't say which power mode is set (error {error}).");
            return mode;
        }
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(PowerSchemes);
        return Guid.TryParse(key?.GetValue(ModeValue(source)) as string, out var stored) ? stored : PowerModes.Balanced;
    }

    /// <summary>
    /// Sets the current power source's mode through PowerSetActiveOverlayScheme, as the Settings slider does, so it
    /// takes effect at once; the other source's is written where Windows keeps it, for when the PC switches source.
    /// </summary>
    public void SetMode(PowerSource source, Guid mode)
    {
        if (source == CurrentSource())
        {
            var error = PowerSetActiveOverlayScheme(mode);
            if (error != 0)
                throw new InvalidOperationException($"Windows refused to set the power mode to {PowerModes.Name(mode)} (error {error}).");
            return;
        }
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(PowerSchemes, writable: true)
            ?? throw new InvalidOperationException("This PC has no power mode settings.");
        key.SetValue(ModeValue(source), mode.ToString(), Microsoft.Win32.RegistryValueKind.String);
    }

    /// <summary>On battery only when Windows says the charger is unplugged; a desktop, or an unknown state, counts as plugged in.</summary>
    private static PowerSource CurrentSource() =>
        GetSystemPowerStatus(out var status) && status.ACLineStatus == 0 ? PowerSource.Dc : PowerSource.Ac;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus status);

    [System.Runtime.InteropServices.LibraryImport("powrprof.dll")]
    private static partial uint PowerGetActualOverlayScheme(out Guid overlay);

    [System.Runtime.InteropServices.LibraryImport("powrprof.dll")]
    private static partial uint PowerSetActiveOverlayScheme(Guid overlay);

    [GeneratedRegex(@"0x[0-9a-fA-F]{8}\b")]
    private static partial Regex HexNumber();

    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex PlanGuid();
}
