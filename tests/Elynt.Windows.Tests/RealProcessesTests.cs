using System.Diagnostics;
using Elynt.Core.Profiles;

namespace Elynt.Windows.Tests;

/// <summary>
/// The real process list and the changes a per-game profile makes to a running program, on a child process this test
/// starts. Skipped elsewhere.
/// </summary>
public sealed class RealProcessesTests
{
    public RealProcessesTests() =>
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs real Windows processes.");

    [Fact]
    public void A_child_process_is_listed_with_its_parent_and_session_and_takes_each_profile_change()
    {
        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            // A child starts at Normal unless its parent runs below it (as CI's test host does), when it takes the parent's.
            var started = Enum.Parse<ProcessPriority>(child.PriorityClass.ToString());
            var processes = new WindowsProcesses();
            var listed = processes.List().Single(p => p.Id == child.Id);
            var exe = listed.ExePath!;
            var cpuSets = new WindowsCpuSets().Read();

            processes.SetPriority(child.Id, ProcessPriority.BelowNormal);
            var lowered = processes.PriorityOf(child.Id, exe);
            processes.SetPriority(child.Id, ProcessPriority.Normal);
            processes.SetEfficiencyMode(child.Id, on: false);
            processes.SetCpuSets(child.Id, [cpuSets[0].Id]);
            processes.SetCpuSets(child.Id, []);

            Assert.EndsWith(@"\cmd.exe", exe, StringComparison.OrdinalIgnoreCase);
            Assert.Equal((Environment.ProcessId, Process.GetCurrentProcess().SessionId, started),
                (listed.ParentId, listed.SessionId, listed.Priority));
            Assert.Equal(ProcessPriority.BelowNormal, lowered);
            Assert.Equal(ProcessPriority.Normal, processes.PriorityOf(child.Id, exe));
            // Another program's .exe under the same id reads as closed, so undo never touches it.
            Assert.Null(processes.PriorityOf(child.Id, @"C:\Games\Valorant\VALORANT.exe"));
        }
        finally
        {
            child.Kill(entireProcessTree: true);
            child.WaitForExit();
        }
    }

    [Fact]
    public void A_process_that_has_closed_has_no_priority_to_read()
    {
        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!;
        child.WaitForExit();

        Assert.Null(new WindowsProcesses().PriorityOf(child.Id, @"C:\Windows\System32\cmd.exe"));
    }

    [Fact]
    public void Every_logical_processor_has_a_CPU_set_and_the_L3_caches_are_found()
    {
        var sets = new WindowsCpuSets().Read();

        Assert.Equal(Environment.ProcessorCount, sets.Count);
        Assert.Equal(sets.Count, sets.Select(s => s.Id).Distinct().Count());
        Assert.Contains(sets, s => s.LastLevelCacheBytes > 0);
    }
}
