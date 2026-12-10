using Elynt.Core.Drivers;
using Elynt.Core.Ipc;
using Elynt.Core.Tweaks;
using Serilog;

namespace Elynt.App.ViewModels;

/// <summary>
/// The Drivers page: each detected GPU, then the chipset driver for the CPU's maker, with its installed driver, a
/// lookup, and a silent install.
/// </summary>
/// <param name="client">The current connection to the service, or null while disconnected.</param>
/// <param name="askToReboot">Shows the reboot prompt after an install whose installer said Windows must restart.</param>
/// <param name="afterInstall">
/// Runs after a driver installs: the window checks for drift again, which re-reads the driver's own settings, since an
/// install can reset them.
/// </param>
/// <param name="jobs">The window's long jobs, which show an install or a clean as a dot on Drivers and on the taskbar button.</param>
public sealed class DriversPageViewModel(DriverReport report, Func<EnginePipeClient?> client, Action<DriverInstallResult> askToReboot,
    Func<Task>? afterInstall = null, LongJobs? jobs = null)
{
    public IReadOnlyList<GpuItemViewModel> Gpus { get; } =
        report.Gpus
            .Concat(report.Chipset is { } chipset
                ? [new InstalledGpu(chipset.Name, DriverRequest.Chipset, chipset.Vendor, chipset.DriverVersion ?? "not installed", "")]
                : [])
            .Select(g => new GpuItemViewModel(g, client, askToReboot, afterInstall, jobs)).ToList();

    public string? Problem { get; } = report.Problem ?? (report.Gpus.Count == 0 ? "No graphics card was found." : null);

    public bool HasProblem => Problem is not null;

    /// <summary>Whether any driver has been checked since the service connected.</summary>
    public bool Checked => Gpus.Any(g => g.UpdateFound is not null);

    /// <summary>The first graphics card, whose installed driver Home's "Drivers not checked yet" names.</summary>
    public InstalledGpu? FirstGpu { get; } = report.Gpus.FirstOrDefault();

    /// <summary>How many drivers had a newer one at their last check, for the Home page.</summary>
    public int UpdatesFound => Gpus.Count(g => g.UpdateFound == true);

    /// <summary>
    /// Looks up the latest driver for every GPU and the chipset, as each one's own check button does. One that is
    /// already checking or installing is left alone, as its buttons are.
    /// </summary>
    public Task CheckAllAsync() => Task.WhenAll(Gpus.Where(g => g.IsIdle).Select(g => g.CheckAsync()));

    /// <summary>Problem-driver warnings, old-driver cleaning and its backups. Loads itself.</summary>
    public DriverCleaningViewModel Cleaning { get; } = Loaded(new DriverCleaningViewModel(client, askToReboot, jobs));

    private static DriverCleaningViewModel Loaded(DriverCleaningViewModel cleaning)
    {
        _ = cleaning.LoadAsync();
        return cleaning;
    }
}

/// <summary>One GPU's card, or the chipset's: its installed driver, a check for a newer one, and the install with its steps.</summary>
/// <param name="jobs">The window's long jobs, which show an install as a dot on Drivers and on the taskbar button.</param>
public sealed class GpuItemViewModel(InstalledGpu gpu, Func<EnginePipeClient?> client, Action<DriverInstallResult> askToReboot,
    Func<Task>? afterInstall = null, LongJobs? jobs = null) : ObservableObject
{
    private bool _useStudio;
    private bool _cleanInstall;
    private bool _leanInstall;
    private bool _isBusy;
    private string _message = "";
    private string? _vendorPage;

    public string Name => gpu.Name;

    public string InstalledVersion => $"Installed driver: {gpu.DriverVersion}";

    private bool IsNvidiaGpu => gpu.Vendor == GpuVendor.Nvidia && gpu.DeviceId != DriverRequest.Chipset;

    /// <summary>Only NVIDIA has a Studio branch.</summary>
    public bool HasBranches => IsNvidiaGpu;

    /// <summary>Only NVIDIA's installer has a clean-install switch.</summary>
    public bool HasCleanInstall => IsNvidiaGpu;

    public bool UseStudio
    {
        get => _useStudio;
        set => Set(ref _useStudio, value);
    }

    public bool CleanInstall
    {
        get => _cleanInstall;
        set => Set(ref _cleanInstall, value);
    }

    /// <summary>Only NVIDIA's package can be stripped to the display driver.</summary>
    public bool CanInstallLean => IsNvidiaGpu;

    public bool LeanInstall
    {
        get => _leanInstall;
        set => Set(ref _leanInstall, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
                OnPropertyChanged(nameof(IsIdle));
        }
    }

    public bool IsIdle => !IsBusy;

    public string Message
    {
        get => _message;
        private set => Set(ref _message, value);
    }

    /// <summary>The vendor's driver page, shown when the app couldn't find or trust a download.</summary>
    public string? VendorPage
    {
        get => _vendorPage;
        private set
        {
            if (!Set(ref _vendorPage, value))
                return;
            OnPropertyChanged(nameof(HasVendorPage));
            OnPropertyChanged(nameof(VendorLink));
        }
    }

    public bool HasVendorPage => VendorPage is not null;

    /// <summary>The vendor page as a link target; a Uri so the link binds without converting a missing page.</summary>
    public Uri? VendorLink => Uri.TryCreate(VendorPage, UriKind.Absolute, out var link) ? link : null;

    /// <summary>Whether the last check found a newer driver, or null before a check that found the latest driver.</summary>
    public bool? UpdateFound
    {
        get => _updateFound;
        private set
        {
            if (!Set(ref _updateFound, value))
                return;
            OnPropertyChanged(nameof(CheckLeads));
            OnPropertyChanged(nameof(InstallLeads));
        }
    }

    private bool? _updateFound;

    /// <summary>"Check for a newer driver" is the card's main button until a check has found the newest driver.</summary>
    public bool CheckLeads => UpdateFound is null;

    /// <summary>
    /// "Download and install" takes over once a check found a newer driver. When the installed driver is the newest,
    /// neither leads: reinstalling it is a rare choice.
    /// </summary>
    public bool InstallLeads => UpdateFound == true;

    /// <summary>Back up and remove this vendor's old driver packages before installing (pnputil; restorable).</summary>
    public bool RemoveOldDrivers
    {
        get => _removeOldDrivers;
        set => Set(ref _removeOldDrivers, value);
    }

    private bool _removeOldDrivers;

    private DriverRequest Request =>
        new(gpu.DeviceId, UseStudio ? DriverBranch.Studio : DriverBranch.GameReady, CleanInstall && HasCleanInstall, LeanInstall && CanInstallLean,
            RemoveOldDrivers);

    public Task CheckAsync() => RunAsync("Looking up the latest driver…", async c =>
    {
        var check = await c.CheckDriverAsync(Request);
        UpdateFound = check.Found ? check.UpdateAvailable : null;
        Message = check.Message;
        VendorPage = check.Found ? null : check.VendorPage;
    });

    /// <summary>
    /// The install under way: its step, with a bar that keeps moving since the service can't say how far a download or
    /// an installer has got.
    /// </summary>
    public LongJob Job { get; } = (jobs ?? new LongJobs()).For(Sections.Drivers);

    /// <summary>
    /// How an install's step reads on the card: "Step 3 of 4: Checking the download's signature…". A lean install has
    /// one more step, unpacking and stripping the package, so it counts five.
    /// </summary>
    public string StepText(DriverInstallProgress progress)
    {
        DriverInstallStage[] steps = Request.Lean
            ? [DriverInstallStage.LookingUp, DriverInstallStage.Downloading, DriverInstallStage.Verifying, DriverInstallStage.Slimming, DriverInstallStage.Installing]
            : [DriverInstallStage.LookingUp, DriverInstallStage.Downloading, DriverInstallStage.Verifying, DriverInstallStage.Installing];
        var step = Array.IndexOf(steps, progress.Stage) + 1;
        return step > 0 ? LongJob.StepText(step, steps.Length, progress.Message) : progress.Message;
    }

    public Task InstallAsync() => RunAsync("Downloading, checking and installing the driver. This can take several minutes…", async c =>
    {
        DriverInstallResult result;
        Job.Start(Message);
        try
        {
            result = await c.InstallDriverAsync(Request, new Progress<DriverInstallProgress>(p =>
            {
                Message = StepText(p);
                Job.Report(null, Message);
            }));
        }
        catch
        {
            Job.End(succeeded: false);
            throw;
        }
        // Ended before the drift check and the restart prompt, which aren't the install.
        Job.End(result.Succeeded);
        Log.Information("Driver install for {Gpu}: {Succeeded} reboot={Reboot} {Message}", gpu.Name, result.Succeeded, result.RebootNeeded, result.Message);
        Message = result.Message;
        VendorPage = result.Succeeded ? null : result.VendorPage;
        // What was the newest driver is now the installed one.
        if (result.Succeeded)
            UpdateFound = false;
        if (result.Succeeded && afterInstall is not null)
            await afterInstall();
        if (result.RebootNeeded)
            askToReboot(result);
    });

    private async Task RunAsync(string working, Func<EnginePipeClient, Task> action)
    {
        if (client() is not { } connection)
        {
            Message = "Not connected to the service.";
            return;
        }

        IsBusy = true;
        Message = working;
        try
        {
            await action(connection);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Driver command for {Gpu} failed", gpu.Name);
            // A lost connection already says, in full, whether anything was changed.
            Message = ex is ServiceConnectionLostException ? ex.Message : $"The service couldn't do this: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
