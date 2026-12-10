using Elynt.Core.Drivers;
using Elynt.Core.Sensors;

namespace Elynt.Core.Checks;

/// <summary>
/// Why a graphics card's driver slowed it down at one moment, in words every vendor's reasons map to. Only some are
/// findings: a card always boosts up to its power limit, so <see cref="PowerCap"/> alone is normal, and a card that is
/// <see cref="Idle"/> has nothing to slow down.
/// </summary>
[Flags]
public enum GpuSlowdowns
{
    None = 0,

    /// <summary>The card had nothing to do (NVML's GPU Idle). Such a moment says nothing about throttling.</summary>
    Idle = 1,

    /// <summary>Held to its power limit, as every card is at full load (NVML's SW Power Cap, IGCL's power caps). Normal.</summary>
    PowerCap = 2,

    /// <summary>Slowed down to cool (NVML's SW and HW Thermal Slowdown, NVAPI's thermal protection, IGCL's thermal limit).</summary>
    Heat = 4,

    /// <summary>The power supply braked it (NVML's HW Power Brake Slowdown, IGCL's power supply alert and current limit).</summary>
    PowerSupply = 8,

    /// <summary>The card's own hardware slowed it, from heat or a power spike (NVML's HW Slowdown).</summary>
    Hardware = 16,

    /// <summary>A power connector isn't plugged in (NVAPI's insufficient power).</summary>
    PowerCable = 32,

    /// <summary>The PC went from mains power to battery (NVAPI's AC to battery).</summary>
    Battery = 64,
}

/// <summary>One graphics card at one moment of a game, as its driver reports it.</summary>
/// <param name="Id">A stable id for the card, e.g. "nvidia:GPU-3f1c…", which its rows' keys end with.</param>
/// <param name="Name">The card's name as its driver gives it, e.g. "NVIDIA GeForce RTX 3080".</param>
/// <param name="Slowdowns">Why the driver slowed it at this moment; None when it didn't (or doesn't say, as on AMD).</param>
/// <param name="TemperatureC">Its temperature, or null when the driver doesn't report it.</param>
/// <param name="HottestC">
/// The top of its temperature range, where the card protects itself, or null when the driver doesn't report one. AMD's
/// driver gives no reason for a slowdown, so a card near this while its clock falls counts as slowing for heat.
/// </param>
/// <param name="ClockMHz">Its graphics clock, or null when the driver doesn't report it.</param>
/// <param name="LoadPercent">How busy it was, or null when the driver doesn't report it.</param>
public sealed record GpuSpeedReading(
    string Id,
    string Name,
    GpuVendor Vendor,
    GpuSlowdowns Slowdowns,
    int? TemperatureC = null,
    int? HottestC = null,
    int? ClockMHz = null,
    int? LoadPercent = null)
{
    /// <summary>Below this load a card counts as idle, as when the game sits in a menu or loads.</summary>
    public const int BusyPercent = 20;

    /// <summary>The card was working: not idle by its driver's reasons, nor below <see cref="BusyPercent"/>.</summary>
    public bool Busy => !Slowdowns.HasFlag(GpuSlowdowns.Idle) && (LoadPercent is not { } load || load >= BusyPercent);

    /// <summary>Its live PCIe link, or null when the driver doesn't report it. It drops while the card idles.</summary>
    public PcieLink? Link { get; init; }

    /// <summary>The most it and its slot reach together, or null when the driver doesn't report it.</summary>
    public PcieLink? BestLink { get; init; }
}

/// <summary>
/// Reads each graphics card's speed and why its driver slowed it, for the checks that run during a game. One per
/// vendor (NVML with NVAPI, IGCL, ADLX); it only reads.
/// </summary>
public interface IGpuSpeed
{
    /// <summary>The graphics cards this driver lists, as they are now; none when it isn't installed.</summary>
    IReadOnlyList<GpuSpeedReading> Read();
}

/// <summary>
/// NVAPI's reasons the driver slowed each NVIDIA card (<c>NvAPI_GPU_GetPerfDecreaseInfo</c>), which add a missing power
/// cable and a switch to battery to NVML's. Only reads.
/// </summary>
public interface INvidiaPerfDecrease
{
    /// <summary>Each NVIDIA card's NV_GPU_PERF_DECREASE flags, in NVAPI's order; empty when NVAPI isn't there.</summary>
    IReadOnlyList<uint> Reasons();
}

/// <summary>Windows' own record of firmware holding the processor back.</summary>
public interface ICpuSpeedLimits
{
    /// <summary>
    /// How many times Windows logged that firmware limited the processor's speed (Kernel-Processor-Power event 37)
    /// between two moments. Throws when the log can't be read.
    /// </summary>
    int FirmwareLimitsBetween(DateTimeOffset from, DateTimeOffset to);
}

/// <summary>
/// How busy one program kept one graphics chip at one moment, as Task Manager's GPU column counts it: its busiest
/// engine on that chip.
/// </summary>
/// <param name="Chip">The chip's name as DirectX gives it, e.g. "Intel(R) UHD Graphics 770".</param>
/// <param name="Integrated">Built into the processor, as opposed to a graphics card.</param>
/// <param name="Percent">How busy the program kept it, 0 to 100; 0 when it didn't use it.</param>
public sealed record GpuChipUse(string Chip, bool Integrated, double Percent);

/// <summary>Which graphics chip a program runs on: Windows' GPU Engine counters, by process and chip. Only reads.</summary>
public interface IGameGpuUse
{
    /// <summary>Every graphics chip Windows lists as working hardware, each with how busy the program keeps it now.</summary>
    IReadOnlyList<GpuChipUse> Read(int processId);
}

/// <summary>Where the PC's power came from and how hard Windows saved it, at one moment.</summary>
/// <param name="OnBattery">The charger was unplugged.</param>
/// <param name="BatterySaver">Windows' battery saver (energy saver) was on.</param>
/// <param name="Mode">The power mode (the Settings slider), or null when Windows didn't say or the plan hides it.</param>
/// <param name="Plan">The active power plan, or null when Windows didn't say.</param>
public sealed record PowerReading(bool OnBattery, bool BatterySaver, Guid? Mode = null, Guid? Plan = null)
{
    /// <summary>A power mode or plan that saves power at the cost of speed: Best power efficiency, or the Power saver plan.</summary>
    public bool SavingMode => Mode == Power.PowerModes.BestPowerEfficiency || Plan == Power.PowerPlans.PowerSaver;
}

/// <summary>Where the PC's power comes from and how hard Windows saves it. Only reads.</summary>
public interface IPowerState
{
    /// <summary>The power source, battery saver, power mode and plan now. Throws when Windows won't say.</summary>
    PowerReading Read();
}

/// <summary>The PC's memory at one moment, as Windows' counters give it.</summary>
/// <param name="LoadPercent">How much of the memory fitted was in use, as Windows' memory load counts it.</param>
/// <param name="CommittedBytes">The memory programs have been promised (the commit charge).</param>
/// <param name="CommitLimitBytes">The most Windows can promise: the memory fitted plus the page file.</param>
/// <param name="PageReadsPerSecond">
/// How often Windows read memory back from the disk (hard faults' page reads), or null when it couldn't be read.
/// </param>
public sealed record MemoryReading(int LoadPercent, long CommittedBytes, long CommitLimitBytes, double? PageReadsPerSecond = null);

/// <summary>The PC's memory load, commit charge and page reads. Only reads.</summary>
public interface IMemoryUse
{
    /// <summary>The memory now. Throws when Windows' counters can't be read.</summary>
    MemoryReading Read();
}

/// <summary>One running program's share of the whole processor since the last read, as Task Manager counts it.</summary>
/// <param name="ParentId">The process that started it, so the game's own children are known.</param>
/// <param name="Name">Its .exe's file name, e.g. "SearchIndexer.exe".</param>
/// <param name="ExePath">Its .exe, or null when Windows won't say (a protected process).</param>
/// <param name="Percent">Its share of every logical processor together, 0 to 100.</param>
public sealed record ProgramCpu(int ProcessId, int ParentId, string Name, string? ExePath, double Percent);

/// <summary>How much of the processor each running program uses. Only reads.</summary>
public interface IProgramCpu
{
    /// <summary>
    /// Each program's share of the processor since the last read; none on the first read, which only starts counting.
    /// </summary>
    IReadOnlyList<ProgramCpu> Read();
}

/// <summary>
/// One sample taken while a game ran: the sensors, each graphics card's speed and slowdowns, and as far as they could
/// be read, the game's graphics chip, the power source, memory, and the other programs' processor use.
/// </summary>
/// <param name="At">How long after the game started it was taken.</param>
/// <param name="Sensors">Temperatures, clocks and loads from v1's sensor sources, each sensor once, from its best source.</param>
public sealed record PlaySample(TimeSpan At, IReadOnlyList<SensorReading> Sensors, IReadOnlyList<GpuSpeedReading> Gpus)
{
    /// <summary>Each graphics chip and how busy the game kept it, or null when that wasn't read.</summary>
    public IReadOnlyList<GpuChipUse>? GameGpus { get; init; }

    /// <summary>The power source and how hard Windows saved power, or null when that wasn't read.</summary>
    public PowerReading? Power { get; init; }

    /// <summary>The PC's memory, or null when it wasn't read.</summary>
    public MemoryReading? Memory { get; init; }

    /// <summary>
    /// The other running programs that used at least <see cref="ProgramFloorPercent"/> of the processor since the sample
    /// before, or null when that wasn't read. The game and the programs it started aren't among them.
    /// </summary>
    public IReadOnlyList<ProgramCpu>? Programs { get; init; }

    /// <summary>A program below this share of the processor isn't kept in a sample: too little to matter.</summary>
    public const double ProgramFloorPercent = 0.5;
}

/// <summary>
/// What the service read while one game ran, for the checks that run during a game: a sample every few seconds, and
/// what Windows logged in the meantime. Judged once the game has closed.
/// </summary>
/// <param name="Game">The game's name.</param>
/// <param name="Every">How often a sample was taken.</param>
public sealed record PlayReadings(string Game, DateTimeOffset StartedAt, DateTimeOffset EndedAt, TimeSpan Every, IReadOnlyList<PlaySample> Samples)
{
    /// <summary>
    /// How many times Windows logged firmware limiting the processor while the game ran, or null when that couldn't be
    /// read (see <see cref="FirmwareLimitsUnread"/>).
    /// </summary>
    public int? FirmwareLimits { get; init; }

    /// <summary>Why the firmware limits couldn't be read, or null when they were (or there was nothing to read them with).</summary>
    public string? FirmwareLimitsUnread { get; init; }

    /// <summary>The game's .exe, whose profile a finding's fix goes in; null when it isn't known.</summary>
    public string? GameExePath { get; init; }

    /// <summary>
    /// What the other programs sent and received over the internet while the game ran, the busiest first (those that
    /// moved at least 10 MB one way); null when the PC's network events couldn't be read.
    /// </summary>
    public IReadOnlyList<Connection.ProgramTransfer>? Transfers { get; init; }

    /// <summary>
    /// The temperatures and clocks over a stretch of the game: the middle value of each across the samples taken in it,
    /// or none when no sample was.
    /// </summary>
    public IReadOnlyList<SensorReading> TemperaturesAndClocks(TimeSpan from, TimeSpan to) => [.. Samples
        .Where(sample => sample.At > from && sample.At <= to)
        .SelectMany(sample => sample.Sensors)
        .Where(sensor => sensor.Kind is SensorKind.Temperature or SensorKind.Clock)
        .GroupBy(sensor => sensor.Id)
        .Select(sensor => sensor.First() with { Value = Math.Round(Middle(sensor.Select(s => s.Value))) })];

    private static double Middle(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
    }
}

/// <summary>What the service reads beside a play session, for the checks that run during a game and the sensor log.</summary>
/// <param name="Sensors">v1's sensor sources, best first: temperatures, clocks and loads.</param>
/// <param name="Gpus">Each GPU vendor's speed and slowdown reasons.</param>
/// <param name="CpuLimits">Windows' log of firmware limiting the processor, or null when it can't be read here.</param>
public sealed record PlayAdapters(IReadOnlyList<ISensorSource> Sensors, IReadOnlyList<IGpuSpeed> Gpus, ICpuSpeedLimits? CpuLimits = null)
{
    /// <summary>Which graphics chip the game runs on, or null when it can't be read here.</summary>
    public IGameGpuUse? GpuUse { get; init; }

    /// <summary>The power source and power-saving settings, or null when they can't be read here.</summary>
    public IPowerState? Power { get; init; }

    /// <summary>The PC's memory, or null when it can't be read here.</summary>
    public IMemoryUse? Memory { get; init; }

    /// <summary>Each program's processor use, or null when it can't be read here.</summary>
    public IProgramCpu? Programs { get; init; }
}
