using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core;
using Elynt.Core.Games;
using Elynt.Core.Ipc;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Tests;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Time.Testing;

namespace Elynt.App.Tests;

/// <summary>
/// What the window says when a command fails instead of answering: what didn't happen and whether anything was
/// changed, in plain words. The error's own text is written for programmers, so it goes to the log, never the page.
/// The service is real, over a pipe, and its saves fail on cue, as a locked or full disk makes them.
/// </summary>
public sealed class ServiceFailureTests : IAsyncLifetime
{
    private const string User = "S-1-5-21-failing";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";
    private const string Denied = @"Access to the path 'C:\ProgramData\Elynt\sessions\S-1-5-21-failing.json' is denied.";
    private static readonly string GameMode = GamingTweaks.GameModeOn.Id;

    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly CancellationTokenSource _stop = new();
    private readonly FailingSessionStore _sessions = new(new InMemorySessionStore());
    private readonly FakeGameSources _pc = new FakeGameSources().File(Valorant);
    private readonly InMemoryGameStore _games = new();
    private readonly FakeRegistry _registry = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 10, 19, 0, 0, TimeSpan.Zero));
    private Task _server = Task.CompletedTask;
    private EnginePipeClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        Assert.True(NewEngine().AddGame(Valorant).Succeeded);
        var server = new EnginePipeServer(
            () => new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous),
            _ => NewEngine(),
            new FakeAdministratorCheck());
        _server = server.RunAsync(_stop.Token);
        _client = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
    }

    private Engine NewEngine() => new(
        Catalogue.Default,
        new SystemAdapters(_registry, new FakeSystemInfo(), Games: _pc),
        _journal,
        User,
        clock: _clock,
        gameStore: _games,
        sessions: _sessions);

    private async Task<ResultsPageViewModel> OpenAsync(CancellationToken ct)
    {
        var page = new ResultsPageViewModel(() => _client, _clock, spotTest: new FakeSpotTestHotkey());
        await page.LoadAsync().WaitAsync(ct);
        return page;
    }

    [Fact(Timeout = 10_000)]
    public async Task Measuring_the_service_couldnt_switch_says_it_wasnt_changed_and_the_switch_goes_back()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);
        _sessions.Failing = true;

        page.MeasureEveryGame = false;
        await WaitUntilAsync(() => page.Message is not null, ct);

        Assert.Equal("Couldn't switch measuring: the service ran into a problem. Measuring wasn't changed. Try again, and " +
                     "restart the PC if it keeps failing.", page.Message);
        Assert.True(page.MeasureEveryGame);
    }

    [Fact(Timeout = 10_000)]
    public async Task Ending_a_spot_test_the_service_failed_in_says_the_app_cant_tell_whether_the_change_went_back()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.True(NewEngine().StartSpotTest(Valorant, GameMode).Succeeded);
        var spot = (await OpenAsync(ct)).Spot;
        _sessions.Failing = true;

        await spot.EndAsync().WaitAsync(ct);

        Assert.Equal("Couldn't end the spot test: the service ran into a problem. The app can't tell whether the change went " +
                     "back as you had it: its own page shows whether it's on now. Press \"End the spot test\" to try once more.",
            spot.Message);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_command_that_never_reached_the_service_says_nothing_was_changed_in_the_connections_own_words()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.True(NewEngine().StartSpotTest(Valorant, GameMode).Succeeded);
        var spot = (await OpenAsync(ct)).Spot;
        await _client.DisposeAsync();

        await spot.EndAsync().WaitAsync(ct);

        Assert.Equal("Couldn't reach the service, so nothing was changed. Close the app and open it again, then try once more.",
            spot.Message);
    }

    [Fact(Timeout = 10_000)]
    public async Task Clear_the_service_failed_in_reads_the_list_again_and_says_the_app_cant_tell_whether_any_were_cleared()
    {
        var ct = TestContext.Current.CancellationToken;
        PlayedValorant();
        var page = await OpenAsync(ct);
        Assert.Equal("VALORANT", page.Report?.Name);
        _sessions.Failing = true;

        await page.ClearAsync().WaitAsync(ct);

        Assert.Equal("Couldn't clear VALORANT's play sessions: the service ran into a problem. The app can't tell whether any " +
                     "were cleared: the list shows the games whose play sessions are still kept.", page.Message);
        Assert.Equal(["VALORANT"], page.Games.Select(g => g.Name));
    }

    [Fact(Timeout = 10_000)]
    public async Task Starting_a_spot_test_of_a_change_that_is_off_the_service_failed_in_says_nothing_was_changed()
    {
        var ct = TestContext.Current.CancellationToken;
        PlayedValorant();
        var spot = (await OpenAsync(ct)).Spot;
        await spot.PickAsync().WaitAsync(ct);
        spot.SelectedChange = spot.Changes.Single(c => c.TweakId == GameMode);
        _sessions.Failing = true;

        await spot.StartAsync().WaitAsync(ct);

        Assert.Equal("Couldn't start the spot test: the service ran into a problem. Nothing was changed. Try again, and restart " +
                     "the PC if it keeps failing.", spot.Message);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_read_with_the_connection_lost_says_what_it_couldnt_read_and_that_nothing_was_changed()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = new ResultsPageViewModel(() => _client, _clock, spotTest: new FakeSpotTestHotkey());
        await _client.DisposeAsync();

        await page.LoadAsync().WaitAsync(ct);

        Assert.Equal("Couldn't read the play sessions: the connection to the service was lost. Nothing was changed. Close the " +
                     "app and open it again, then try once more.", page.Message);
    }

    /// <summary>VALORANT was played once, so Results lists it and opens its report.</summary>
    private void PlayedValorant()
    {
        var at = _clock.GetUtcNow().AddHours(-2);
        _sessions.Save(User, SessionBook.Empty with { Sessions = [new PlaySession(Guid.NewGuid(), Valorant, "VALORANT", Valorant, at, at.AddHours(1))] });
    }

    /// <summary>A pick-one row's failure (the window's own view model needs WPF, so its words are checked here).</summary>
    [Fact]
    public void A_choice_the_service_failed_in_says_what_didnt_happen_and_where_to_see_whether_anything_changed()
    {
        var words = ServiceFailure.Words(new EngineServiceException(Denied), "Couldn't switch to Ultimate",
            "The app can't tell whether anything was changed: the Undo history shows it.");

        Assert.Equal("Couldn't switch to Ultimate: the service ran into a problem. The app can't tell whether anything was " +
                     "changed: the Undo history shows it.", words);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellation)
    {
        while (!condition())
            await Task.Delay(10, cancellation);
    }

    /// <summary>The service's play sessions, whose saves fail once <see cref="Failing"/> is set.</summary>
    private sealed class FailingSessionStore(ISessionStore inner) : ISessionStore
    {
        public bool Failing { get; set; }

        public SessionBook Load(string user) => inner.Load(user);

        public void Save(string user, SessionBook book)
        {
            if (Failing)
                throw new UnauthorizedAccessException(Denied);
            inner.Save(user, book);
        }

        public IReadOnlyList<float>? LoadFrames(string user, Guid session) => inner.LoadFrames(user, session);

        public void SaveFrames(string user, Guid session, IReadOnlyList<float> frameTimesMs) => inner.SaveFrames(user, session, frameTimesMs);

        public void DeleteFrames(string user, Guid session) => inner.DeleteFrames(user, session);
    }
}
