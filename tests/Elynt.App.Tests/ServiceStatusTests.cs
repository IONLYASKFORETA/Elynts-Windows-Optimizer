using Elynt.App.ViewModels;
using Elynt.Core.Setup;

namespace Elynt.App.Tests;

/// <summary>
/// The page every page shows while the window can't use its service: which status shows, its words, and whether it
/// offers Retry or "Set up the service".
/// </summary>
public class ServiceStatusTests
{
    [Fact]
    public async Task On_first_run_the_page_offers_to_set_up_the_service_without_asking_Windows_yet()
    {
        var setup = new FakeServiceSetup(ServiceSetupState.NotInstalled);
        var connection = new ServiceConnection(setup);

        var ready = await connection.PrepareAsync();

        Assert.Equal((false, StatusOffer.SetUp, true, 0), (ready, connection.Status.Offer, connection.Status.ShowsPage, setup.Asked));
    }

    [Fact]
    public async Task The_first_run_page_says_what_the_service_is_for_what_to_press_and_that_nothing_was_changed()
    {
        var connection = new ServiceConnection(new FakeServiceSetup(ServiceSetupState.NotInstalled));

        await connection.PrepareAsync();

        Assert.Equal(
            ("Set up the service to start",
             "Elynt's Windows Optimizer makes every change through its own background service, which isn't set up on this PC yet. " +
             "Setting it up needs admin rights once: press Set up the service, then choose Yes when Windows asks. " +
             "Nothing has been changed on this PC.",
             "The background service isn't set up yet."),
            (connection.Status.Title, connection.Status.Words, connection.Status.Footer));
    }

    [Fact]
    public async Task Set_up_the_service_asks_Windows_for_permission_and_then_goes_on_to_connect()
    {
        var setup = new FakeServiceSetup(ServiceSetupState.NotInstalled);
        var connection = new ServiceConnection(setup);
        await connection.PrepareAsync();

        var ready = await connection.PrepareAsync(setUp: true);

        Assert.Equal((true, 1, ConnectionStatus.Connecting), (ready, setup.Asked, connection.Status));
    }

    [Fact]
    public async Task Saying_no_to_Windows_on_first_run_offers_set_up_again_and_says_nothing_was_changed()
    {
        var setup = new FakeServiceSetup(ServiceSetupState.NotInstalled) { UserSaysYes = false };
        var connection = new ServiceConnection(setup);

        var ready = await connection.PrepareAsync(setUp: true);

        Assert.False(ready);
        Assert.Equal(
            ("The service isn't set up",
             "The background service wasn't set up, so nothing can be changed yet, and nothing has been changed on this PC. " +
             "It needs admin rights once: press Set up the service, then choose Yes when Windows asks.",
             StatusOffer.SetUp,
             true),
            (connection.Status.Title, connection.Status.Words, connection.Status.Offer, connection.Status.ShowsPage));
    }

    [Theory]
    [InlineData(ServiceSetupState.Outdated)]
    [InlineData(ServiceSetupState.Stopped)]
    public async Task A_service_set_up_before_is_updated_or_started_straight_away(ServiceSetupState state)
    {
        // The user set it up once already, so updating it after an app update, or starting it, asks Windows unprompted.
        var setup = new FakeServiceSetup(state);
        var connection = new ServiceConnection(setup);

        var ready = await connection.PrepareAsync();

        Assert.Equal((true, 1), (ready, setup.Asked));
    }

    [Theory]
    [InlineData(ServiceSetupState.Outdated, "The service needs an update",
        "The background service needs updating to match this version of the app, so nothing can be changed yet, and " +
        "nothing has been changed on this PC. Updating it needs admin rights: press Retry, then choose Yes when Windows asks.")]
    [InlineData(ServiceSetupState.Stopped, "The service isn't running",
        "The background service is set up but stopped, so nothing can be changed yet, and nothing has been changed on " +
        "this PC. Starting it needs admin rights: press Retry, then choose Yes when Windows asks.")]
    public async Task Saying_no_to_Windows_about_a_service_set_up_before_offers_retry(ServiceSetupState state, string title, string words)
    {
        var connection = new ServiceConnection(new FakeServiceSetup(state) { UserSaysYes = false });

        var ready = await connection.PrepareAsync();

        Assert.False(ready);
        Assert.Equal((title, words, StatusOffer.Retry, true),
            (connection.Status.Title, connection.Status.Words, connection.Status.Offer, connection.Status.ShowsPage));
    }

    [Theory]
    [InlineData(ServiceSetupState.NotInstalled, "Setting up the service",
        "Installing the background service. Windows will ask for permission once: choose Yes to go on.")]
    [InlineData(ServiceSetupState.Outdated, "Updating the service",
        "Updating the background service to match this version of the app. Windows will ask for permission: choose Yes to go on.")]
    [InlineData(ServiceSetupState.Stopped, "Starting the service",
        "Starting the background service. Windows will ask for permission: choose Yes to go on.")]
    public async Task While_Windows_asks_for_permission_the_page_says_so_and_offers_no_button(ServiceSetupState state, string title, string words)
    {
        var connection = new ServiceConnection(new FakeServiceSetup(state));
        var shown = Record(connection);

        await connection.PrepareAsync(setUp: true);

        Assert.Contains(new ConnectionStatus(title, words, words, StatusOffer.Nothing, ShowsPage: true), shown);
    }

    [Theory]
    [InlineData(ServiceSetupState.Ready)]
    [InlineData(ServiceSetupState.NoBundledService)] // a developer build, whose service is installed by hand
    public async Task A_service_that_needs_nothing_is_connected_to_without_asking_Windows(ServiceSetupState state)
    {
        var setup = new FakeServiceSetup(state);
        var connection = new ServiceConnection(setup);

        var ready = await connection.PrepareAsync();

        Assert.Equal((true, 0), (ready, setup.Asked));
        Assert.Equal(
            new ConnectionStatus(
                "Connecting to the service",
                "Connecting to the Elynt Optimizer service, which makes every change for the app. This takes a few seconds.",
                "Connecting to the Elynt Optimizer service…",
                StatusOffer.Nothing,
                ShowsPage: true),
            connection.Status);
    }

    [Fact]
    public async Task A_service_the_window_cannot_reach_offers_retry_and_says_nothing_was_changed()
    {
        var connection = new ServiceConnection(new FakeServiceSetup(ServiceSetupState.Ready));
        await connection.PrepareAsync();

        connection.Unreachable();

        Assert.Equal(
            new ConnectionStatus(
                "Can't reach the service",
                "The window couldn't reach the Elynt Optimizer service, so nothing can be changed yet, and nothing has been " +
                "changed on this PC. The service may still be starting: press Retry in a moment. If it keeps failing, restart " +
                "the PC, which starts the service again.",
                "Can't reach the Elynt Optimizer service.",
                StatusOffer.Retry,
                ShowsPage: true),
            connection.Status);
    }

    [Fact]
    public async Task Losing_the_connection_offers_retry_and_says_the_last_change_may_or_may_not_have_gone_through()
    {
        var connection = new ServiceConnection(new FakeServiceSetup(ServiceSetupState.Ready));
        await connection.PrepareAsync();
        connection.Connected();

        connection.Lost();

        Assert.Equal(
            new ConnectionStatus(
                "Lost the connection to the service",
                "The window lost its connection to the Elynt Optimizer service. Changes already made stay in place. If you " +
                "had just changed something, the window can't tell whether that went through: the Undo history shows it " +
                "once the window connects again. Press Retry to connect again.",
                "Lost the connection to the service. Press Retry.",
                StatusOffer.Retry,
                ShowsPage: true),
            connection.Status);
    }

    [Fact]
    public async Task Once_connected_the_pages_show_and_the_sidebar_says_the_switches_are_live()
    {
        var connection = new ServiceConnection(new FakeServiceSetup(ServiceSetupState.Ready));
        await connection.PrepareAsync();

        connection.Connected();

        Assert.Equal(
            (false, StatusOffer.Nothing, "Connected. Every switch shows the setting as it is on this PC right now."),
            (connection.Status.ShowsPage, connection.Status.Offer, connection.Status.Footer));
    }

    [Fact]
    public async Task A_refused_account_keeps_the_administrators_only_page_with_nothing_to_retry()
    {
        // How the account signed in decides the answer, so trying again can't change it.
        var connection = new ServiceConnection(new FakeServiceSetup(ServiceSetupState.Ready));
        await connection.PrepareAsync();

        connection.Refused();

        Assert.Equal(
            (false, StatusOffer.Nothing, "The service is running, but it only serves administrator accounts."),
            (connection.Status.ShowsPage, connection.Status.Offer, connection.Status.Footer));
    }

    /// <summary>Every status the page shows, in order.</summary>
    private static List<ConnectionStatus> Record(ServiceConnection connection)
    {
        var shown = new List<ConnectionStatus>();
        connection.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ServiceConnection.Status))
                shown.Add(connection.Status);
        };
        return shown;
    }
}
