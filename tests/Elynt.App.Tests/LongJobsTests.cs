using Elynt.App.ViewModels;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>Long jobs as the whole window follows them: the sidebar's dots and the taskbar button.</summary>
public sealed class LongJobsTests
{
    [Fact]
    public void A_page_with_a_job_running_has_a_dot_until_the_job_ends()
    {
        var jobs = new LongJobs();
        var repair = jobs.For(Sections.Repair);

        repair.Start("Repair the network connection");
        var running = jobs.Running.Keys.ToList();
        repair.End(succeeded: true);

        Assert.Equal([Sections.Repair], running);
        Assert.Empty(jobs.Running);
    }

    [Fact]
    public void A_job_with_no_percentage_says_which_step_it_is_on_and_its_bar_keeps_moving()
    {
        var jobs = new LongJobs();
        var drivers = jobs.For(Sections.Drivers);

        drivers.Start("Downloading, checking and installing the driver…");
        drivers.Step(3, 4, "Checking the download's signature…");

        Assert.Equal(("Step 3 of 4: Checking the download's signature…", true, 0.0), (drivers.Text, drivers.IsIndeterminate, drivers.Value));
        // The dot says it too, on hover.
        Assert.Equal("Step 3 of 4: Checking the download's signature…", jobs.Running[Sections.Drivers]);
    }

    [Fact]
    public void A_report_that_arrives_after_the_job_ended_does_not_bring_its_dot_back()
    {
        var jobs = new LongJobs();
        var cleanup = jobs.For(Sections.Cleanup);
        cleanup.Start("Cleaning…");
        cleanup.End(succeeded: true);

        // The service sent it just before the end, and it came in after.
        cleanup.Report(1, "Cleaning Thumbnail cache (4 of 4)…");

        Assert.Equal((false, false, "Cleaning…"), (cleanup.IsRunning, cleanup.IsIndeterminate, cleanup.Text));
        Assert.Empty(jobs.Running);
    }

    [Fact]
    public void The_taskbar_button_shows_how_far_the_job_has_got_and_moves_while_it_cannot_tell()
    {
        var jobs = new LongJobs();
        var cleanup = jobs.For(Sections.Cleanup);
        var idle = (jobs.TaskbarState, jobs.TaskbarValue);

        cleanup.Start("Cleaning…");
        var starting = (jobs.TaskbarState, jobs.TaskbarValue);
        cleanup.Report(0.5, "Cleaning Thumbnail cache (3 of 4)…");
        var halfway = (jobs.TaskbarState, jobs.TaskbarValue);
        cleanup.End(succeeded: true);

        Assert.Equal((TaskbarState.None, 0.0), idle);
        Assert.Equal((TaskbarState.Indeterminate, 0.0), starting);
        Assert.Equal((TaskbarState.Normal, 0.5), halfway);
        Assert.Equal((TaskbarState.None, 0.0), (jobs.TaskbarState, jobs.TaskbarValue));
    }

    [Fact]
    public void A_failed_job_turns_the_taskbar_button_red_until_the_user_looks_at_its_page()
    {
        var jobs = new LongJobs { Watching = Sections.Gaming };
        var drivers = jobs.For(Sections.Drivers);

        drivers.Start("Downloading, checking and installing the driver…");
        drivers.Report(null, "Step 2 of 4: Downloading driver 591.86…");
        drivers.End(succeeded: false);
        var failed = (jobs.TaskbarState, jobs.TaskbarValue, jobs.Running.Count);
        // The window went to the background: nobody is looking.
        jobs.Watching = null;
        var away = jobs.TaskbarState;
        jobs.Watching = Sections.Drivers;

        Assert.Equal((TaskbarState.Error, 1.0, 0), failed);
        Assert.Equal(TaskbarState.Error, away);
        Assert.Equal((TaskbarState.None, 0.0), (jobs.TaskbarState, jobs.TaskbarValue));
    }

    [Fact]
    public void A_job_that_fails_on_the_page_the_user_is_looking_at_leaves_the_taskbar_button_plain()
    {
        var jobs = new LongJobs { Watching = Sections.Repair };
        var repair = jobs.For(Sections.Repair);

        repair.Start("Repair the network connection");
        repair.End(succeeded: false);

        Assert.Equal(TaskbarState.None, jobs.TaskbarState);
    }

    [Fact]
    public void A_job_still_running_keeps_the_taskbar_button_on_its_progress_until_it_ends_too()
    {
        var jobs = new LongJobs();
        var cleanup = jobs.For(Sections.Cleanup);
        var apps = jobs.For(Sections.Apps);

        cleanup.Start("Cleaning…");
        apps.Start("Starting…");
        apps.Report(0.25, "1 of 2: Installing Discord…");
        cleanup.End(succeeded: false);
        var running = (jobs.TaskbarState, jobs.TaskbarValue);
        apps.End(succeeded: true);

        Assert.Equal((TaskbarState.Normal, 0.25), running);
        Assert.Equal((TaskbarState.Error, 1.0), (jobs.TaskbarState, jobs.TaskbarValue));
    }
}
