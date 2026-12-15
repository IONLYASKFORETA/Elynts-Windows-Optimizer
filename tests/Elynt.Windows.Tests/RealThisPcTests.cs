using Elynt.Core.Measuring;

namespace Elynt.Windows.Tests;

/// <summary>
/// This PC's Windows adapters: telling real restarts from Fast Startup in Windows' log of each start (anywhere), and
/// reading the real log, performance counters and console sign-in (on Windows; skipped elsewhere).
/// </summary>
public sealed class RealThisPcTests
{
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    private static LoggedStart Start(double hours, double seconds, bool afterInstall = false) =>
        new(Monday.AddHours(hours), Monday.AddHours(hours).AddSeconds(seconds + 90), seconds * 1000, afterInstall);

    private static KernelStart Kernel(double hours, int bootType) => new(Monday.AddHours(hours).AddSeconds(2), bootType);

    [Fact]
    public void Each_start_takes_the_boot_type_logged_early_in_it_and_one_without_is_left_out()
    {
        var boots = WindowsBootEvents.Match(
            [Start(0, 41), Start(24, 12), Start(48, 95, afterInstall: true), Start(72, 40)],
            [Kernel(0, 0), Kernel(24, 1), Kernel(48, 0)]);

        Assert.Equal(
            [(Monday, 41.0, BootKind.Restart), (Monday.AddHours(24), 12.0, BootKind.FastStartup), (Monday.AddHours(48), 95.0, BootKind.AfterUpdate)],
            boots.Select(b => (b.StartedAt, b.Duration.TotalSeconds, b.Kind)));
    }

    [Fact]
    public void A_resume_from_hibernation_is_not_a_real_restart_either()
    {
        var boot = Assert.Single(WindowsBootEvents.Match([Start(0, 9)], [Kernel(0, 2)]));

        Assert.Equal(BootKind.FastStartup, boot.Kind);
    }

    [Fact]
    public void Windows_log_of_each_start_reads_with_how_long_each_took()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows' event logs.");

        IReadOnlyList<BootRecord> boots;
        try
        {
            boots = new WindowsBootEvents().Boots();
        }
        catch (InvalidOperationException ex) when (ex.InnerException is System.Diagnostics.Eventing.Reader.EventLogNotFoundException)
        {
            Assert.Skip(ex.Message);
            return;
        }

        Assert.All(boots, boot =>
        {
            Assert.True(boot.StartedAt < DateTimeOffset.UtcNow);
            Assert.InRange(boot.Duration.TotalSeconds, 0.1, 3600);
        });
        Assert.Equal(boots.OrderBy(b => b.StartedAt), boots);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_background_load_reads_programs_memory_and_cpu_as_task_manager_counts_them()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows performance counters.");

        using var load = new WindowsBackgroundLoad();
        await Task.Delay(500, TestContext.Current.CancellationToken);
        var sample = load.Read();

        Assert.InRange(sample.Programs, 10, 100_000);
        Assert.InRange(sample.MemoryInUseGb, 0.1, 4096);
        Assert.InRange(sample.CpuPercent, 0, 100);
    }

    [Fact]
    public void The_console_sign_in_is_in_the_past_when_someone_is_signed_in()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows sessions.");

        var signedIn = WindowsSessionWatch.ConsoleSignInTime();

        Assert.True(signedIn is null || signedIn < DateTimeOffset.UtcNow);
    }
}
