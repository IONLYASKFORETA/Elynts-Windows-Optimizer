using System.Diagnostics;
using Elynt.Core.Checks;

namespace Elynt.Windows.Tests;

/// <summary>
/// The readers sampled beside a play session for the checks of what a game had to work with: the GPU Engine counters'
/// instance names (anywhere), and on Windows (skipped elsewhere) reading the real counters, power status, Windows'
/// firmware speed-limit events, memory and the programs' processor use.
/// </summary>
public sealed class RealInGameReadersTests
{
    [Fact]
    public void A_GPU_Engine_counter_instance_names_the_process_the_chip_and_the_engine()
    {
        var engine = WindowsGameGpuUse.Parse("pid_11360_luid_0x00000001_0x0000D3B1_phys_0_eng_3_engtype_3D");

        Assert.Equal(new GpuEngineInstance(11360, (1L << 32) | 0xD3B1, 3, "3D"), engine);
    }

    [Theory]
    [InlineData("pid_4_luid_0x00000000_0x0000C2F5_phys_0_eng_10_engtype_VideoDecode", "VideoDecode")]
    [InlineData("pid_4_luid_0x00000000_0x0000C2F5_phys_0_eng_1_engtype_Compute_0", "Compute_0")]
    public void Every_kind_of_engine_parses(string instance, string type) =>
        Assert.Equal((4, 0xC2F5L, type), WindowsGameGpuUse.Parse(instance) is { } e ? (e.ProcessId, e.Luid, e.EngineType) : default);

    [Theory]
    [InlineData("_Total")]
    [InlineData("pid_x_luid_0x00000000_0x0000C2F5_phys_0_eng_0_engtype_3D")]
    [InlineData("luid_0x00000000_0x0000C2F5_phys_0")]
    public void Any_other_instance_name_is_left_out(string instance) => Assert.Null(WindowsGameGpuUse.Parse(instance));

    [Fact]
    public void The_GPU_counters_list_every_graphics_chip_with_this_process_use_of_it()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows' GPU counters.");
        using var gpus = new WindowsGameGpuUse();

        IReadOnlyList<GpuChipUse> chips;
        try
        {
            chips = gpus.Read(Environment.ProcessId);
        }
        catch (InvalidOperationException ex)
        {
            // A runner with no GPU driver has no GPU Engine counters.
            Assert.Skip(ex.Message);
            return;
        }

        Assert.All(chips, chip =>
        {
            Assert.False(string.IsNullOrWhiteSpace(chip.Chip));
            Assert.InRange(chip.Percent, 0, 100);
        });
    }

    [Fact]
    public void The_power_status_reads_without_a_powercfg_run()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows' power status.");

        var power = new WindowsPowerState().Read();

        // Every PC runs some power plan, whether or not it has a battery or a power mode.
        Assert.NotNull(power.Plan);
        Assert.NotEqual(Guid.Empty, power.Plan);
    }

    [Fact]
    public void The_firmware_speed_limit_query_reads_the_System_log()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows' event log.");
        var limits = new WindowsCpuSpeedLimits();
        var now = DateTimeOffset.UtcNow;

        // The query runs; most PCs, and every CI runner, have none. Nothing is logged in the future.
        Assert.InRange(limits.FirmwareLimitsBetween(now.AddDays(-7), now), 0, int.MaxValue);
        Assert.Equal(0, limits.FirmwareLimitsBetween(now.AddDays(1), now.AddDays(2)));
    }

    [Fact]
    public void Memory_reads_with_a_load_and_commit_within_the_limit()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows' memory counters.");
        using var memory = new WindowsMemoryUse();

        var reading = memory.Read();

        Assert.InRange(reading.LoadPercent, 1, 100);
        Assert.InRange(reading.CommittedBytes, 1, reading.CommitLimitBytes);
        Assert.True(reading.PageReadsPerSecond is null or >= 0);
    }

    [Fact]
    public void A_busy_program_shows_its_share_of_the_processor_from_the_second_read()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows' process list.");
        var programs = new WindowsProgramCpu();

        var first = programs.Read();
        // Keeps one processor busy for a moment, so this process used some of it.
        var busy = Stopwatch.StartNew();
        while (busy.ElapsedMilliseconds < 300)
            Thread.SpinWait(1000);
        var second = programs.Read();

        Assert.Empty(first);
        var self = Assert.Single(second, p => p.ProcessId == Environment.ProcessId);
        Assert.True(self.Percent > 0, $"This process used {self.Percent}% of the processor.");
        Assert.Equal(Environment.ProcessPath, self.ExePath, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(Path.GetFileName(Environment.ProcessPath), self.Name, StringComparer.OrdinalIgnoreCase);
    }
}
