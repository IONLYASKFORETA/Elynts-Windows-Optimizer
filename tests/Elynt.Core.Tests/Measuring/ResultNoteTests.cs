using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Profiles;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// The tray note about a result: it goes out only when a game's verdict arrives or changes, never after every play
/// session. Play sessions are recorded from scripted frames as the game starts and closes, changes are made between
/// them through the Engine, and the notes are taken as the window takes them.
/// </summary>
public sealed class ResultNoteTests : IDisposable
{
    private const string User = "S-1-5-21-test";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";

    private static readonly TweakDefinition PointerPrecision = GamingTweaks.EnhancePointerPrecisionOff;

    private readonly FakeGameSources _pc = new FakeGameSources().File(Valorant).Version(Valorant, "9.11.0.2735");
    private readonly FakeSystemInfo _windows = new() { OsBuild = "26100.4652" };
    private readonly FakeRegistry _registry = new();
    private readonly InMemoryGameStore _gameStore = new();
    private readonly InMemorySessionStore _sessions = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 11, 2, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessEvents _events = new();
    private readonly FakeFrameCapture _capture = new();
    private readonly SessionRecorder _recorder;
    private ProfileNotes _notes = new();
    private int _nextPid = 100;

    public ResultNoteTests()
    {
        _recorder = new SessionRecorder(_events, _capture, _ => Engine, _clock);
        Assert.True(Engine.AddGame(Valorant).Succeeded);
    }

    public void Dispose() => _recorder.Dispose();

    private Engine Engine => new(
        Catalogue.Default,
        new SystemAdapters(_registry, _windows, Games: _pc),
        _journal,
        User,
        clock: _clock,
        gameStore: _gameStore,
        profileNotes: _notes,
        sessions: _sessions,
        random: new Random(1));

    /// <summary>
    /// Plays one session per (FPS, 1% lows) pair, each with its warm-up and then 7 minutes of play, a day apart.
    /// </summary>
    private void Play(params (double Fps, double Lows)[] sessions)
    {
        foreach (var (fps, lows) in sessions)
        {
            var rows = FakeFrameCapture.Session(fps, lows, TimeSpan.FromMinutes(7)).ToList();
            _capture.Next(rows);
            var pid = _nextPid++;
            _events.Start(pid, Valorant, User);
            _clock.Advance(TimeSpan.FromMilliseconds(rows.Sum(f => f.FrameTimeMs)));
            _events.Exit(pid);
            _clock.Advance(TimeSpan.FromDays(1));
        }
    }

    /// <summary>The notes waiting for the window, as its tray takes them.</summary>
    private IReadOnlyList<ProfileNote> Notes() => Engine.TakeProfileNotes();

    /// <summary>Four sessions before the change, then three after it that make it better: the verdict arrives with the third.</summary>
    private void PlayUntilBetter()
    {
        Play((150, 100), (152, 101), (149, 99), (151, 100));
        Assert.True(Engine.Apply(PointerPrecision.Id).Succeeded);
        Play((151, 115), (150, 116), (152, 114));
    }

    [Fact]
    public void No_note_goes_out_while_there_is_not_enough_play_yet()
    {
        Play((150, 100), (152, 101), (149, 99), (151, 100));
        Assert.True(Engine.Apply(PointerPrecision.Id).Succeeded);
        Play((151, 115), (150, 116));

        Assert.Equal(Verdict.NotEnoughPlay, Engine.GetGameReport(Valorant).Newest?.Verdict);
        Assert.Empty(Notes());
    }

    [Fact]
    public void A_note_goes_out_when_the_first_verdict_arrives()
    {
        PlayUntilBetter();

        var note = Assert.Single(Notes());
        Assert.Equal((ProfileNoteKind.Verdict, Valorant), (note.Kind, note.GameId));
        Assert.Equal("New result in VALORANT", note.Title);
        Assert.Equal(
            $"Better after {PointerPrecision.Name}: 1% lows up, average FPS about the same. Click here to see it on Results.",
            note.Message);
    }

    [Fact]
    public void No_note_goes_out_after_another_session_that_leaves_the_verdict_as_it_was()
    {
        PlayUntilBetter();
        Notes();

        Play((149, 115));

        Assert.Equal(Verdict.Better, Engine.GetGameReport(Valorant).Newest?.Verdict);
        Assert.Empty(Notes());
    }

    [Fact]
    public void One_note_goes_out_when_the_verdict_changes_and_none_while_it_falls_back_to_not_enough_play()
    {
        PlayUntilBetter();
        Notes();

        // Slower sessions pull the play since the change down, through "not enough play yet" (no note) to worse.
        var notes = new List<ProfileNote>();
        for (var i = 0; i < 12; i++)
        {
            Play((130, 80));
            notes.AddRange(Notes());
        }

        Assert.Equal(Verdict.Worse, Engine.GetGameReport(Valorant).Newest?.Verdict);
        var note = Assert.Single(notes);
        Assert.Equal(("VALORANT's result changed", Valorant), (note.Title, note.GameId));
        Assert.StartsWith($"Now worse after {PointerPrecision.Name} (it was better): Average FPS down", note.Message);
    }

    [Fact]
    public void A_restarted_service_does_not_tell_a_verdict_again()
    {
        PlayUntilBetter();
        Notes();

        // A restart: the notes waiting are gone, and a new Engine reads the same play sessions.
        _notes = new ProfileNotes();
        Play((149, 115));

        Assert.Empty(Notes());
    }

    [Fact]
    public void A_new_group_of_changes_tells_its_own_verdict_when_it_arrives()
    {
        PlayUntilBetter();
        Play((149, 115));
        Notes();

        Assert.True(Engine.Apply(GamingTweaks.MultiplaneOverlayOff.Id).Succeeded);
        Play((150, 115), (151, 116), (149, 114));

        var note = Assert.Single(Notes());
        Assert.Equal("New result in VALORANT", note.Title);
        Assert.StartsWith($"No clear difference after {GamingTweaks.MultiplaneOverlayOff.Name}: ", note.Message);
    }
}
