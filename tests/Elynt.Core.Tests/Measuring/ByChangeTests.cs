using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// Results by change: each change a before-and-after compared, where it lives, and its verdict in each game, read
/// through the Results commands. Play sessions are recorded from scripted frames as two games start and close, with
/// changes made between them through the Engine. The random source is seeded, so every verdict is the same on every run.
/// </summary>
public sealed class ByChangeTests : IDisposable
{
    private const string User = "S-1-5-21-test";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";
    private const string Apex = @"C:\Games\Apex Legends\r5apex.exe";

    private static readonly TweakDefinition PointerPrecision = GamingTweaks.EnhancePointerPrecisionOff;
    private static readonly TweakDefinition Multiplane = GamingTweaks.MultiplaneOverlayOff;

    private readonly FakeGameSources _pc = new FakeGameSources().File(Valorant).Version(Valorant, "9.11.0.2735").File(Apex).Version(Apex, "2.1.0.0");
    private readonly FakeSystemInfo _windows = new() { OsBuild = "26100.4652" };
    private readonly FakeRegistry _registry = new();
    private readonly InMemoryGameStore _gameStore = new();
    private readonly InMemorySessionStore _sessions = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 11, 2, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessEvents _events = new();
    private readonly FakeFrameCapture _capture = new();
    private readonly SessionRecorder _recorder;
    private int _nextPid = 100;

    public ByChangeTests()
    {
        _recorder = new SessionRecorder(_events, _capture, _ => Engine, _clock);
        Assert.True(Engine.AddGame(Valorant).Succeeded);
        Assert.True(Engine.AddGame(Apex).Succeeded);
    }

    public void Dispose() => _recorder.Dispose();

    private Engine Engine => new(
        Catalogue.Default,
        new SystemAdapters(_registry, _windows, Games: _pc),
        _journal,
        User,
        clock: _clock,
        gameStore: _gameStore,
        sessions: _sessions,
        random: new Random(1));

    /// <summary>Plays one 7-minute session of the game per (FPS, 1% lows) pair, each with its warm-up, a day apart.</summary>
    private void Play(string game, params (double Fps, double Lows)[] sessions)
    {
        foreach (var (fps, lows) in sessions)
        {
            var rows = FakeFrameCapture.Session(fps, lows, TimeSpan.FromMinutes(7)).ToList();
            _capture.Next(rows);
            var pid = _nextPid++;
            _events.Start(pid, game, User);
            _clock.Advance(TimeSpan.FromMilliseconds(rows.Sum(f => f.FrameTimeMs)));
            _events.Exit(pid);
            _clock.Advance(TimeSpan.FromDays(1));
        }
    }

    private void Apply(TweakDefinition tweak) => Assert.True(Engine.Apply(tweak.Id).Succeeded);

    [Fact]
    public void Changes_made_together_each_list_the_one_verdict_they_share_and_how_many_others_were_made_with_them()
    {
        Play(Valorant, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        Apply(Multiplane);
        Play(Valorant, (151, 115), (150, 116), (152, 114), (149, 115));

        var changes = Engine.ListResultsByChange();

        Assert.Equal([Multiplane.Id, PointerPrecision.Id], changes.Select(c => c.TweakId));
        var verdicts = changes.Select(c => Assert.Single(c.Games)).ToList();
        Assert.All(verdicts, game => Assert.Equal((Valorant, "VALORANT", Verdict.Better, 1), (game.GameId, game.Game, game.Comparison.Verdict, game.OtherChanges)));
        // The game's own before-and-after, not one worked out for each change.
        var newest = Engine.GetGameReport(Valorant).Newest!;
        Assert.All(verdicts, game => Assert.Equal((newest.Reason, newest.ChangedBy, newest.Changes.Count), (game.Comparison.Reason, game.Comparison.ChangedBy, game.Comparison.Changes.Count)));
    }

    [Fact]
    public void A_change_lists_its_verdict_in_each_game_that_compared_it_the_newest_played_first()
    {
        Play(Valorant, (150, 100), (152, 101), (149, 99), (151, 100));
        Play(Apex, (100, 70), (101, 71), (99, 69), (100, 70));
        Apply(PointerPrecision);
        Play(Valorant, (151, 115), (150, 116), (152, 114), (149, 115));
        Play(Apex, (90, 70), (91, 70), (89, 71), (90, 69));

        var change = Assert.Single(Engine.ListResultsByChange());

        Assert.Equal((PointerPrecision.Name, "Gaming"), (change.Name, change.Where));
        Assert.Equal(
            [(Apex, Verdict.Worse, 0), (Valorant, Verdict.Better, 0)],
            change.Games.Select(g => (g.GameId, g.Comparison.Verdict, g.OtherChanges)));
    }

    [Fact]
    public void Where_a_change_lives_names_its_page_and_the_group_it_sits_in()
    {
        Play(Valorant, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PlaceboTweaks.NetworkThrottlingOff);
        Play(Valorant, (151, 100));

        Assert.Equal("Gaming · Possible placebo", Assert.Single(Engine.ListResultsByChange()).Where);
    }

    [Fact]
    public void Undo_this_change_undoes_it_and_its_verdict_stays_listed_with_nothing_left_to_undo()
    {
        Play(Valorant, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        Play(Valorant, (151, 115), (150, 116), (152, 114));
        var change = Assert.Single(Engine.ListResultsByChange());
        Assert.True(change.CanUndo);

        Assert.True(Engine.UndoChange(change.ChangeId).Succeeded);

        Assert.Equal(TweakState.Off, Engine.ListTweaks().Single(t => t.Id == PointerPrecision.Id).State);
        var undone = Assert.Single(Engine.ListResultsByChange());
        Assert.Equal((change.ChangeId, false, Verdict.Better), (undone.ChangeId, undone.CanUndo, undone.Games[0].Comparison.Verdict));
    }

    [Fact]
    public void A_verdict_from_before_an_update_says_the_comparison_started_again_since()
    {
        Play(Valorant, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        Play(Valorant, (151, 115), (150, 116), (152, 114));
        _pc.Version(Valorant, "9.12.0.1");
        Play(Valorant, (151, 115));

        var game = Assert.Single(Assert.Single(Engine.ListResultsByChange()).Games);

        Assert.Equal((Verdict.Better, "Game update to 9.12.0.1"), (game.Comparison.Verdict, game.StartedAgain?.What));
    }

    [Fact]
    public void Only_changes_made_from_the_Undo_history_are_listed_not_undoing_one_or_a_change_with_no_play_before_it()
    {
        Apply(Multiplane);
        Play(Valorant, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        Play(Valorant, (151, 115), (150, 116), (152, 114));
        Assert.True(Engine.UndoTweak(PointerPrecision.Id).Succeeded);
        Play(Valorant, (150, 100));

        // Multiplane was on from the first session, so nothing compared it; the undo is listed under the change it undid.
        var change = Assert.Single(Engine.ListResultsByChange());
        Assert.Equal(PointerPrecision.Id, change.TweakId);
        Assert.Equal(Verdict.Better, Assert.Single(change.Games).Comparison.Verdict);
    }
}
