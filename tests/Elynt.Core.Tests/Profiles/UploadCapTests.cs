using Elynt.Core.Journal;
using Elynt.Core.Profiles;
using Elynt.Core.Qos;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests.Profiles;

/// <summary>
/// A per-game profile's upload cap, through the Engine's profile commands: one app's uploads limited by a QoS throttle
/// policy in the active store while the game runs, gone when it closes, and nothing left after a crash or a restart.
/// </summary>
public class UploadCapTests
{
    private const string User = "S-1-5-21-test";
    private const string Game = @"C:\Games\Valorant\VALORANT.exe";
    private const int GamePid = 4242;
    private const string OneDrive = @"C:\Users\Aden\AppData\Local\Microsoft\OneDrive\OneDrive.exe";
    private const ulong OneMegabit = 1_000_000;

    private readonly FakeRegistry _registry = new();
    private readonly FakeSystemInfo _system = new();
    private readonly InMemoryJournalStore _journalStore = new();
    private readonly InMemoryProfileStore _profiles = new();
    private readonly FakeProcesses _processes = new();
    private readonly FakeQosPolicies _qos = new();

    private Engine NewEngine() => new(
        Catalogue.Default,
        new SystemAdapters(_registry, _system) { Processes = _processes, Timer = new FakeTimerResolution(), Qos = _qos },
        new ChangeJournal(_journalStore),
        User,
        profiles: _profiles);

    private Engine EngineWith(GameProfile profile)
    {
        var engine = NewEngine();
        var saved = engine.SaveProfile(profile);
        Assert.True(saved.Succeeded, saved.Message);
        return engine;
    }

    [Fact]
    public void A_saved_profile_keeps_its_upload_cap()
    {
        var profile = new GameProfile(Game) { UploadCap = new UploadCap(OneDrive, OneMegabit) };
        EngineWith(profile);

        var loaded = Assert.Single(NewEngine().ListProfiles());

        Assert.Equal(new UploadCap(OneDrive, OneMegabit), loaded.UploadCap);
        Assert.Equal(profile, loaded);
        Assert.NotEqual(profile with { UploadCap = new UploadCap(OneDrive, 2 * OneMegabit) }, loaded);
    }

    [Fact]
    public void An_app_s_uploads_are_capped_while_the_game_runs_and_the_cap_is_gone_after_it_closes()
    {
        _processes.Run(Game, GamePid);
        var engine = EngineWith(new GameProfile(Game) { UploadCap = new UploadCap(OneDrive, OneMegabit) });

        var started = engine.StartProfile(Game, GamePid);
        var during = Assert.Single(_qos.Policies(QosStore.Active));
        _processes.Exit(GamePid);
        var stopped = engine.StopProfile(Game);

        Assert.True(started.Succeeded, started.Message);
        Assert.Equal((OneDrive, (ulong?)OneMegabit, (int?)null), (during.App, during.ThrottleBitsPerSecond, during.Dscp));
        Assert.Empty(_qos.Policies(QosStore.Persistent));
        Assert.True(stopped.Succeeded, stopped.Message);
        Assert.Empty(_qos.Policies(QosStore.Active));
        Assert.Empty(new ChangeJournal(_journalStore).UndoableTweakIds(User));
    }

    [Fact]
    public void After_a_crash_and_restart_nothing_is_left_and_recovery_reports_no_problem()
    {
        _processes.Run(Game, GamePid);
        EngineWith(new GameProfile(Game) { UploadCap = new UploadCap(OneDrive, OneMegabit) }).StartProfile(Game, GamePid);

        // The PC crashes mid-game and restarts: Windows has dropped the active store, and the service starts again.
        _processes.Exit(GamePid);
        _qos.Restart();
        var recovered = NewEngine().RecoverTemporaryChanges();

        Assert.True(recovered.Succeeded, recovered.Message);
        Assert.Empty(recovered.Problems);
        Assert.Empty(_qos.Policies(QosStore.Active));
        Assert.Empty(new ChangeJournal(_journalStore).UsersWithTemporaryChanges());
    }

    [Fact]
    public void When_only_the_service_stopped_mid_game_recovery_removes_the_cap()
    {
        _processes.Run(Game, GamePid);
        EngineWith(new GameProfile(Game) { UploadCap = new UploadCap(OneDrive, OneMegabit) }).StartProfile(Game, GamePid);

        // The service dies mid-game but Windows keeps running, so the policy is still in the active store.
        _processes.Exit(GamePid);
        var recovered = NewEngine().RecoverTemporaryChanges();

        Assert.True(recovered.Succeeded, recovered.Message);
        Assert.Empty(_qos.Policies(QosStore.Active));
        Assert.Empty(new ChangeJournal(_journalStore).UsersWithTemporaryChanges());
    }

    [Theory]
    [InlineData(@"C:\Program Files\Riot Vanguard\vgc.exe", OneMegabit,
        "'vgc.exe' is anti-cheat, so a profile never caps its uploads.")]
    [InlineData(@"C:\Program Files (x86)\EasyAntiCheat_EOS\EasyAntiCheat_EOS.exe", OneMegabit,
        "'EasyAntiCheat_EOS.exe' is anti-cheat, so a profile never caps its uploads.")]
    [InlineData(@"C:\Windows\System32\svchost.exe", OneMegabit,
        "'svchost.exe' is part of Windows, so a profile never caps its uploads.")]
    [InlineData(Game, OneMegabit,
        "A profile can't cap its own game's uploads: the game would lag.")]
    [InlineData("OneDrive.exe", OneMegabit,
        "'OneDrive.exe' isn't a full path to a program.")]
    [InlineData(OneDrive, 0UL,
        "An upload cap of 0 would stop OneDrive.exe sending anything. Choose a speed above 0.")]
    public void A_profile_never_caps_anti_cheat_Windows_itself_or_its_own_game(string app, ulong bitsPerSecond, string why)
    {
        var refused = NewEngine().SaveProfile(new GameProfile(Game) { UploadCap = new UploadCap(app, bitsPerSecond) });

        Assert.False(refused.Succeeded);
        Assert.Equal($"{why} The profile wasn't saved.", refused.Message);
        Assert.Empty(NewEngine().ListProfiles());
    }

    [Fact]
    public void A_cap_on_anti_cheat_saved_by_hand_is_still_never_made()
    {
        const string Vanguard = @"C:\Program Files\Riot Vanguard\vgc.exe";
        _processes.Run(Game, GamePid);
        _profiles.Save(User, [new GameProfile(Game) { UploadCap = new UploadCap(Vanguard, OneMegabit) }]);

        var started = NewEngine().StartProfile(Game, GamePid);

        Assert.False(started.Succeeded);
        Assert.Equal(
            ["Cap vgc.exe's uploads while playing: This change is never allowed: vgc.exe is anti-cheat, so its uploads are never capped. Nothing was changed."],
            started.Problems);
        Assert.Empty(_qos.Policies(QosStore.Active));
    }

    [Fact]
    public void QoS_policies_the_app_didn_t_make_are_left_as_they_are()
    {
        var mine = new QosPolicy("My OneDrive limit", OneDrive, ThrottleBitsPerSecond: 4_000_000);
        var lasting = new QosPolicy("Office upload limit", OneDrive, Dscp: 8, ThrottleBitsPerSecond: 2_000_000);
        _qos.Set(mine, QosStore.Active);
        _qos.Set(lasting, QosStore.Persistent);
        _processes.Run(Game, GamePid);
        var engine = EngineWith(new GameProfile(Game) { UploadCap = new UploadCap(OneDrive, OneMegabit) });

        engine.StartProfile(Game, GamePid);
        _processes.Exit(GamePid);
        var stopped = engine.StopProfile(Game);

        Assert.True(stopped.Succeeded, stopped.Message);
        Assert.Equal([mine], _qos.Policies(QosStore.Active));
        Assert.Equal([lasting], _qos.Policies(QosStore.Persistent));
    }

    [Fact]
    public void The_cap_shows_in_the_Undo_history_by_the_app_s_name_while_the_game_runs()
    {
        _processes.Run(Game, GamePid);
        var engine = EngineWith(new GameProfile(Game) { UploadCap = new UploadCap(OneDrive, OneMegabit) });

        engine.StartProfile(Game, GamePid);

        Assert.Equal(["Cap OneDrive.exe's uploads while playing"], engine.ListHistory().Select(c => c.TweakName));
    }
}
