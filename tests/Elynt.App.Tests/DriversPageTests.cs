using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core.Drivers;
using Elynt.Core.Ipc;
using Elynt.Core.Tests;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>
/// The Drivers page's cards against the screenshot tour's made-up PC, served over a real pipe as the app sees it: which
/// button leads before and after a check.
/// </summary>
public sealed class DriversPageTests : IAsyncLifetime
{
    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("elynt-drivers-page-");
    private readonly CancellationTokenSource _stop = new();
    private Task _server = Task.CompletedTask;
    private EnginePipeClient _client = null!;
    private DriverReport _report = null!;

    public async ValueTask InitializeAsync()
    {
        var engine = SamplePc.NewEngine(_scratch.FullName);
        var server = new EnginePipeServer(
            () => new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous),
            _ => engine,
            new FakeAdministratorCheck());
        _server = server.RunAsync(_stop.Token);
        _client = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
        _report = await _client.GetDriversAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
        _scratch.Delete(recursive: true);
    }

    private GpuItemViewModel Card(InstalledGpu gpu, LongJobs? jobs = null) => new(gpu, () => _client, _ => { }, jobs: jobs);

    [Fact]
    public void An_install_says_which_step_it_is_on_out_of_the_steps_it_takes()
    {
        var card = Card(_report.Gpus[0]);
        var verifying = new DriverInstallProgress(DriverInstallStage.Verifying, "Checking the download's signature…");
        var installing = new DriverInstallProgress(DriverInstallStage.Installing, "Installing driver 591.86. The screen may flicker…");
        var full = (card.StepText(verifying), card.StepText(installing));

        // A lean install unpacks and strips the package as a step of its own.
        card.LeanInstall = true;

        Assert.Equal(("Step 3 of 4: Checking the download's signature…", "Step 4 of 4: Installing driver 591.86. The screen may flicker…"), full);
        Assert.Equal(("Step 3 of 5: Checking the download's signature…", "Step 5 of 5: Installing driver 591.86. The screen may flicker…"),
            (card.StepText(verifying), card.StepText(installing)));
    }

    [Fact(Timeout = 10_000)]
    public async Task An_install_puts_a_dot_on_Drivers_and_a_moving_bar_on_its_card_until_it_ends()
    {
        var jobs = new LongJobs();
        var card = Card(_report.Gpus[0], jobs);
        await card.CheckAsync().WaitAsync(TestContext.Current.CancellationToken);
        var checkedOnly = jobs.Running.Count;
        var (dotted, moving) = (false, false);
        jobs.PropertyChanged += (_, _) => (dotted, moving) = (dotted || jobs.Running.ContainsKey(Sections.Drivers), moving || card.Job.IsIndeterminate);

        await card.InstallAsync().WaitAsync(TestContext.Current.CancellationToken);

        // A check is a quick lookup, not a long job.
        Assert.Equal(0, checkedOnly);
        Assert.Equal((true, true), (dotted, moving));
        Assert.Equal((0, TaskbarState.None, false), (jobs.Running.Count, jobs.TaskbarState, card.Job.IsRunning));
    }

    [Fact(Timeout = 10_000)]
    public async Task Removing_old_drivers_puts_a_dot_on_Drivers_until_it_ends()
    {
        var jobs = new LongJobs();
        var cleaning = new DriverCleaningViewModel(() => _client, _ => { }, jobs);
        await cleaning.LoadAsync().WaitAsync(TestContext.Current.CancellationToken);
        var loaded = jobs.Running.Count;
        var dotted = false;
        jobs.PropertyChanged += (_, _) => dotted |= jobs.Running.ContainsKey(Sections.Drivers);

        await cleaning.CleanAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, loaded);
        Assert.True(dotted);
        Assert.Equal((0, TaskbarState.None), (jobs.Running.Count, jobs.TaskbarState));
    }

    [Fact(Timeout = 10_000)]
    public async Task Check_leads_until_the_newest_driver_is_known_then_a_newer_one_puts_install_first()
    {
        var card = Card(_report.Gpus[0]);
        var before = (card.CheckLeads, card.InstallLeads);

        await card.CheckAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal((true, false), before);
        Assert.Equal((false, true), (card.CheckLeads, card.InstallLeads));
        Assert.Equal("Driver 591.86 is available; you have 591.74.", card.Message);
    }

    [Fact(Timeout = 10_000)]
    public async Task Once_the_newer_driver_is_installed_install_no_longer_leads()
    {
        var card = Card(_report.Gpus[0]);
        await card.CheckAsync().WaitAsync(TestContext.Current.CancellationToken);

        await card.InstallAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal((false, false, false), (card.CheckLeads, card.InstallLeads, card.UpdateFound));
    }

    [Fact(Timeout = 10_000)]
    public async Task Neither_button_leads_once_the_check_finds_the_installed_driver_is_the_newest()
    {
        var chipset = _report.Chipset!;
        var card = Card(new InstalledGpu(chipset.Name, DriverRequest.Chipset, chipset.Vendor, chipset.DriverVersion!, ""));

        await card.CheckAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal((false, false), (card.CheckLeads, card.InstallLeads));
        Assert.StartsWith("You have the latest", card.Message);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_check_that_finds_no_driver_leaves_check_leading()
    {
        var card = Card(_report.Gpus[0]);
        // The sample PC's lookup has no Studio driver.
        card.UseStudio = true;

        await card.CheckAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal((true, false, true), (card.CheckLeads, card.InstallLeads, card.HasVendorPage));
    }
}
