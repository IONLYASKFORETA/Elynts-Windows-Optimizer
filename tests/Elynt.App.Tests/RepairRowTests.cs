using Elynt.App.ViewModels;
using Elynt.Core.Repair;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>A repair tool's row: how long the tool takes, and how its run is going or went.</summary>
public sealed class RepairRowTests
{
    private const string Id = RepairToolIds.NetworkRepair;

    private static readonly RepairToolView Tool = new(Id, Sections.Repair, "Repair the network connection", "Resets the network.",
        ["ipconfig.exe /flushdns", "netsh.exe winsock reset", "netsh.exe int ip reset"], RestartNeed.Restart, "Needs a restart.",
        Confirmation: null, IsFollowUp: false, Available: true, NotAvailableReason: null) { RunTime = "Under a minute" };

    private static RepairResult Result(bool succeeded) => new(Id, succeeded, "Summary.", false, null, null, "log");

    [Fact]
    public void A_row_says_running_with_its_step_then_done()
    {
        var row = new RepairToolItemViewModel(Tool);
        var before = (row.RowStatus, row.RunTime);

        row.Start();
        var starting = row.RowStatus;
        row.Report(new RepairProgress(Id, 2, 3, "Reset Winsock", null, null));
        // An output line belongs to the step under way.
        row.Report(new RepairProgress(Id, 2, 3, "Reset Winsock", null, "Successfully reset the Winsock Catalog."));
        var stepping = row.RowStatus;
        row.Finish(Result(succeeded: true));

        Assert.Equal((null, "Under a minute"), before);
        Assert.Equal(("Running…", "Running… step 2 of 3"), (starting, stepping));
        Assert.Equal(("Done", false), (row.RowStatus, row.HasFailed));
    }

    [Fact]
    public void A_row_whose_run_failed_says_so_until_it_runs_again()
    {
        var row = new RepairToolItemViewModel(Tool);

        row.Start();
        row.Finish(Result(succeeded: false));
        var failed = (row.RowStatus, row.HasFailed);
        row.Start();

        Assert.Equal(("Failed", true), failed);
        Assert.Equal(("Running…", false), (row.RowStatus, row.HasFailed));
    }

    [Fact]
    public void A_running_tool_puts_a_dot_on_Repair_and_its_progress_on_the_taskbar_until_it_ends()
    {
        var jobs = new LongJobs();
        var row = new RepairToolItemViewModel(Tool, jobs);

        row.Start();
        row.Report(new RepairProgress(Id, 2, 4, "Reset Winsock", null, null));
        var stepping = (jobs.Running[Sections.Repair], jobs.TaskbarState);
        // A line with the step's percentage moves the taskbar button's bar, which covers the whole run: one step done,
        // and half of the second, of four.
        row.Report(new RepairProgress(Id, 2, 4, "Reset Winsock", 50, "50% done."));
        var counting = (jobs.TaskbarState, jobs.TaskbarValue);
        row.Finish(Result(succeeded: false));

        Assert.Equal(("Repair the network connection: step 2 of 4", TaskbarState.Indeterminate), stepping);
        Assert.Equal((TaskbarState.Normal, 0.375), counting);
        Assert.Empty(jobs.Running);
        Assert.Equal(TaskbarState.Error, jobs.TaskbarState);
    }

    [Fact]
    public void A_step_reported_after_the_run_ended_does_not_bring_running_back()
    {
        var row = new RepairToolItemViewModel(Tool);
        row.Start();
        row.Report(new RepairProgress(Id, 3, 3, "Reset TCP/IP", null, null));
        row.Finish(Result(succeeded: true));

        row.Report(new RepairProgress(Id, 3, 3, "Reset TCP/IP", null, "Resetting Global, OK!"));

        Assert.Equal(("Done", false, null), (row.RowStatus, row.IsRunning, row.StepText));
        Assert.Empty(row.Output);
    }
}
