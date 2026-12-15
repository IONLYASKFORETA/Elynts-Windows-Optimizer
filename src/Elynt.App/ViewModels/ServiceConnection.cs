using Elynt.Core.Setup;

namespace Elynt.App.ViewModels;

/// <summary>Checks and sets up the background service. The real one is <c>ServiceBootstrap</c>; tests and the tour swap in their own.</summary>
public interface IServiceSetup
{
    /// <summary>Whether the service is installed, current and running. Reads only, so it needs no admin rights.</summary>
    Task<ServiceSetupState> CheckAsync();

    /// <summary>Installs, updates or starts the service, which needs admin rights: Windows asks the user first. False when they said No or setup failed.</summary>
    Task<bool> SetUpAsync();
}

/// <summary>The button the status page offers for the next step.</summary>
public enum StatusOffer
{
    Nothing,
    Retry,
    /// <summary>"Set up the service".</summary>
    SetUp,
}

/// <summary>
/// One state of the window's connection to its service, in plain words: the status page's title and words, the
/// sidebar's one line under its dot, and the button for the next step.
/// </summary>
/// <param name="ShowsPage">
/// Whether the status page shows in place of the pages. Not once connected, and not to a refused account, which sees
/// the administrators-only page instead.
/// </param>
public sealed record ConnectionStatus(string Title, string Words, string Footer, StatusOffer Offer, bool ShowsPage)
{
    public bool OffersRetry => Offer == StatusOffer.Retry;

    public bool OffersSetUp => Offer == StatusOffer.SetUp;

    /// <summary>While the window checks and connects to the service, the first thing it shows.</summary>
    public static ConnectionStatus Connecting { get; } = new(
        "Connecting to the service",
        "Connecting to the Elynt Optimizer service, which makes every change for the app. This takes a few seconds.",
        "Connecting to the Elynt Optimizer service…",
        StatusOffer.Nothing,
        ShowsPage: true);

    /// <summary>The pages show, so the page says nothing.</summary>
    public static ConnectionStatus Connected { get; } = new(
        "", "", "Connected. Every switch shows the setting as it is on this PC right now.", StatusOffer.Nothing, ShowsPage: false);

    /// <summary>The administrators-only page shows instead.</summary>
    public static ConnectionStatus Refused { get; } = new(
        "", "", "The service is running, but it only serves administrator accounts.", StatusOffer.Nothing, ShowsPage: false);

    /// <summary>The service didn't answer the connect, or stopped answering while the window read it.</summary>
    public static ConnectionStatus Unreachable { get; } = new(
        "Can't reach the service",
        "The window couldn't reach the Elynt Optimizer service, so nothing can be changed yet, and nothing has been " +
        "changed on this PC. The service may still be starting: press Retry in a moment. If it keeps failing, restart " +
        "the PC, which starts the service again.",
        "Can't reach the Elynt Optimizer service.",
        StatusOffer.Retry,
        ShowsPage: true);

    /// <summary>The service stopped answering while the window was using it, perhaps part-way through a change.</summary>
    public static ConnectionStatus Lost { get; } = new(
        "Lost the connection to the service",
        "The window lost its connection to the Elynt Optimizer service. Changes already made stay in place. If you " +
        "had just changed something, the window can't tell whether that went through: the Undo history shows it " +
        "once the window connects again. Press Retry to connect again.",
        "Lost the connection to the service. Press Retry.",
        StatusOffer.Retry,
        ShowsPage: true);

    /// <summary>The service isn't installed yet, and the user hasn't pressed "Set up the service".</summary>
    public static ConnectionStatus FirstRun { get; } = new(
        "Set up the service to start",
        "Elynt's Windows Optimizer makes every change through its own background service, which isn't set up on this PC yet. " +
        "Setting it up needs admin rights once: press Set up the service, then choose Yes when Windows asks. " +
        "Nothing has been changed on this PC.",
        "The background service isn't set up yet.",
        StatusOffer.SetUp,
        ShowsPage: true);

    /// <summary>The user said No to Windows' permission prompt for the first setup, or setup failed.</summary>
    public static ConnectionStatus NotSetUp { get; } = new(
        "The service isn't set up",
        "The background service wasn't set up, so nothing can be changed yet, and nothing has been changed on this PC. " +
        "It needs admin rights once: press Set up the service, then choose Yes when Windows asks.",
        "The background service isn't set up yet.",
        StatusOffer.SetUp,
        ShowsPage: true);

    /// <summary>The user said No to updating the service after an app update, or the update failed.</summary>
    public static ConnectionStatus NotUpdated { get; } = new(
        "The service needs an update",
        "The background service needs updating to match this version of the app, so nothing can be changed yet, and " +
        "nothing has been changed on this PC. Updating it needs admin rights: press Retry, then choose Yes when Windows asks.",
        "The background service needs an update.",
        StatusOffer.Retry,
        ShowsPage: true);

    /// <summary>The user said No to starting a stopped service, or it failed to start.</summary>
    public static ConnectionStatus NotStarted { get; } = new(
        "The service isn't running",
        "The background service is set up but stopped, so nothing can be changed yet, and nothing has been changed on " +
        "this PC. Starting it needs admin rights: press Retry, then choose Yes when Windows asks.",
        "The background service isn't running.",
        StatusOffer.Retry,
        ShowsPage: true);

    /// <summary>While Windows asks for permission to set the service up, to update it or to start it.</summary>
    public static ConnectionStatus SettingUp(ServiceSetupState state) => state switch
    {
        ServiceSetupState.Outdated => Waiting("Updating the service",
            "Updating the background service to match this version of the app. Windows will ask for permission: choose Yes to go on."),
        ServiceSetupState.Stopped => Waiting("Starting the service",
            "Starting the background service. Windows will ask for permission: choose Yes to go on."),
        _ => Waiting("Setting up the service",
            "Installing the background service. Windows will ask for permission once: choose Yes to go on."),
    };

    /// <summary>A step under way, with nothing to press: the sidebar says the same.</summary>
    private static ConnectionStatus Waiting(string title, string words) => new(title, words, words, StatusOffer.Nothing, ShowsPage: true);
}

/// <summary>
/// Where the window stands with its service, which the window's status page shows in place of every page that needs
/// the service. Before each connect it checks the service is set up: on first run it waits for the user to press
/// "Set up the service", and a service set up before is updated or started straight away. The window reports how
/// the connect went.
/// </summary>
public sealed class ServiceConnection(IServiceSetup setup) : ObservableObject
{
    private ConnectionStatus _status = ConnectionStatus.Connecting;

    public ConnectionStatus Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    /// <summary>
    /// Checks the service before connecting, and sets it up when it needs it (Windows asks the user for permission).
    /// True when the window should go on and connect; otherwise <see cref="Status"/> says why not and what to press.
    /// </summary>
    /// <param name="setUp">The user pressed "Set up the service", so a service not yet installed is set up too.</param>
    public async Task<bool> PrepareAsync(bool setUp = false)
    {
        Status = ConnectionStatus.Connecting;
        var state = await setup.CheckAsync();
        // A UAC prompt out of nowhere is the worst first look at the app, so the first setup waits for the button.
        if (state == ServiceSetupState.NotInstalled && !setUp)
        {
            Status = ConnectionStatus.FirstRun;
            return false;
        }
        if (state is not (ServiceSetupState.NotInstalled or ServiceSetupState.Outdated or ServiceSetupState.Stopped))
            return true;

        Status = ConnectionStatus.SettingUp(state);
        if (await setup.SetUpAsync())
        {
            Status = ConnectionStatus.Connecting;
            return true;
        }
        Status = state switch
        {
            ServiceSetupState.Outdated => ConnectionStatus.NotUpdated,
            ServiceSetupState.Stopped => ConnectionStatus.NotStarted,
            _ => ConnectionStatus.NotSetUp,
        };
        return false;
    }

    /// <summary>The window reached the service and read it: the pages show.</summary>
    public void Connected() => Status = ConnectionStatus.Connected;

    /// <summary>The window couldn't reach the service, or it stopped answering while the window read it.</summary>
    public void Unreachable() => Status = ConnectionStatus.Unreachable;

    /// <summary>The service stopped answering while the window was using it.</summary>
    public void Lost() => Status = ConnectionStatus.Lost;

    /// <summary>The service won't serve this account, which the administrators-only page explains.</summary>
    public void Refused() => Status = ConnectionStatus.Refused;
}
