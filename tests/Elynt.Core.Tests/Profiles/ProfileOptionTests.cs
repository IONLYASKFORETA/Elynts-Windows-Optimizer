using Elynt.Core.Journal;
using Elynt.Core.Profiles;
using Elynt.Core.Registry;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests.Profiles;

/// <summary>
/// The gentler per-game profile options, through the Engine's profile commands: background apps' priority lowered,
/// the game kept out of Efficiency mode and on the right cores, each undone when the game closes.
/// </summary>
public class ProfileOptionTests
{
    private const string User = "S-1-5-21-test";
    private const string Game = @"C:\Games\Valorant\VALORANT.exe";
    private const int GamePid = 4242;
    private const string Discord = @"C:\Users\Aden\AppData\Local\Discord\Discord.exe";
    private const string Chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";

    private readonly FakeRegistry _registry = new();
    private readonly FakeSystemInfo _system = new();
    private readonly InMemoryJournalStore _journalStore = new();
    private readonly InMemoryProfileStore _profiles = new();
    private readonly FakeProcesses _processes = new();

    private readonly FakeGameSources _games = new();
    private readonly FakeCpuSets _cpuSets = new();

    private Engine NewEngine() => new(
        Catalogue.Default,
        new SystemAdapters(_registry, _system, Games: _games) { Processes = _processes, Timer = new FakeTimerResolution(), CpuSets = _cpuSets },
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
    public void Background_apps_run_at_below_normal_priority_while_the_game_runs_and_go_back_after()
    {
        _processes.Run(Game, GamePid).Run(Discord, 100).Run(Chrome, 200);
        var engine = EngineWith(new GameProfile(Game) { LowerBackgroundPriority = true });

        var started = engine.StartProfile(Game, GamePid);
        var during = (_processes.PriorityOf(100), _processes.PriorityOf(200), _processes.PriorityOf(GamePid));
        _processes.Exit(GamePid);
        var stopped = engine.StopProfile(Game);

        Assert.True(started.Succeeded, started.Message);
        Assert.Equal((ProcessPriority.BelowNormal, ProcessPriority.BelowNormal, ProcessPriority.Normal), during);
        Assert.True(stopped.Succeeded, stopped.Message);
        Assert.Equal((ProcessPriority.Normal, ProcessPriority.Normal), (_processes.PriorityOf(100), _processes.PriorityOf(200)));
    }

    [Fact]
    public void The_game_is_kept_out_of_Efficiency_mode_while_it_runs()
    {
        _processes.Run(Game, GamePid);
        var engine = EngineWith(new GameProfile(Game) { KeepOutOfEfficiencyMode = true });

        var started = engine.StartProfile(Game, GamePid);

        Assert.True(started.Succeeded, started.Message);
        Assert.False(_processes.EfficiencyModeOf(GamePid));
        // The change belongs to the game's process and ends with it, so nothing is left to put back.
        Assert.Empty(new ChangeJournal(_journalStore).EntriesFor(User));
    }

    /// <summary>A Ryzen 9 7950X3D: CPU sets 256–271, the first CCD's eight with the 96 MB V-Cache, the second's with 32 MB.</summary>
    private void UseRyzen7950X3D()
    {
        _system.Hardware = HardwareTraits.AmdCpu | HardwareTraits.NvidiaGpu | HardwareTraits.DualCcdX3dCpu;
        _cpuSets.Sets = [.. Enumerable.Range(0, 16).Select(i => new CpuSet(256 + i, EfficiencyClass: 0, LastLevelCacheBytes: i < 8 ? 96L << 20 : 32L << 20))];
    }

    /// <summary>A Core i7-13700K: CPU sets 256–271 are its eight P-cores with two threads each, 272–279 its E-cores.</summary>
    private void UseCoreI7_13700K()
    {
        _system.Hardware = HardwareTraits.IntelCpu | HardwareTraits.NvidiaGpu;
        _cpuSets.Sets = [.. Enumerable.Range(0, 24).Select(i => new CpuSet(256 + i, EfficiencyClass: i < 16 ? 1 : 0, LastLevelCacheBytes: 30L << 20))];
    }

    [Fact]
    public void On_a_dual_CCD_X3D_the_game_is_kept_on_the_V_Cache_cores()
    {
        UseRyzen7950X3D();
        _processes.Run(Game, GamePid);
        var engine = EngineWith(new GameProfile(Game) { Cores = CoreChoice.VCache });

        var offered = engine.ProfileCoreChoice();
        var started = engine.StartProfile(Game, GamePid);

        Assert.Equal(CoreChoice.VCache, offered);
        Assert.True(started.Succeeded, started.Message);
        Assert.Equal(Enumerable.Range(256, 8), _processes.CpuSetsOf(GamePid));
    }

    [Fact]
    public void On_an_Intel_hybrid_the_game_is_kept_on_the_P_cores()
    {
        UseCoreI7_13700K();
        _processes.Run(Game, GamePid);
        var engine = EngineWith(new GameProfile(Game) { Cores = CoreChoice.PCores });

        var offered = engine.ProfileCoreChoice();
        var started = engine.StartProfile(Game, GamePid);

        Assert.Equal(CoreChoice.PCores, offered);
        Assert.True(started.Succeeded, started.Message);
        Assert.Equal(Enumerable.Range(256, 16), _processes.CpuSetsOf(GamePid));
    }

    [Fact]
    public void A_processor_without_V_Cache_or_P_cores_offers_no_core_choice_and_a_profile_can_t_ask_for_one()
    {
        // A Ryzen 7 7800X3D: one CCD, so every core already has the V-Cache.
        _system.Hardware = HardwareTraits.AmdCpu | HardwareTraits.NvidiaGpu;
        _cpuSets.Sets = [.. Enumerable.Range(0, 16).Select(i => new CpuSet(256 + i, EfficiencyClass: 0, LastLevelCacheBytes: 96L << 20))];
        var engine = NewEngine();

        var offered = engine.ProfileCoreChoice();
        var vCache = engine.SaveProfile(new GameProfile(Game) { Cores = CoreChoice.VCache });
        var pCores = engine.SaveProfile(new GameProfile(Game) { Cores = CoreChoice.PCores });

        Assert.Equal(CoreChoice.AllCores, offered);
        Assert.Equal(
            "Keeping the game on the V-Cache cores only fits a Ryzen 9 X3D with two CCDs (7900X3D, 7950X3D, 9900X3D or 9950X3D), " +
            "and this PC's processor isn't one. The profile wasn't saved.",
            vCache.Message);
        Assert.Equal(
            "Keeping the game on the P-cores only fits an Intel processor with P-cores and E-cores, and this PC's processor isn't one. " +
            "The profile wasn't saved.",
            pCores.Message);
        Assert.Empty(engine.ListProfiles());
    }

    [Fact]
    public void A_game_that_refuses_changes_to_its_process_is_reported_once_and_nothing_else_is_tried()
    {
        UseRyzen7950X3D();
        _processes.Run(Game, GamePid).Run(Discord, 100).Refuse(GamePid);
        var engine = EngineWith(new GameProfile(Game)
        {
            Priority = GamePriority.High, KeepOutOfEfficiencyMode = true, Cores = CoreChoice.VCache, LowerBackgroundPriority = true,
        });

        var started = engine.StartProfile(Game, GamePid);

        Assert.False(started.Succeeded);
        Assert.Equal(
            [
                "Windows couldn't change VALORANT's priority, Efficiency mode or cores: Access is denied. Some anti-cheats " +
                "protect their game like this, so nothing else was tried. To raise its priority anyway, turn on \"Start a " +
                "game at high priority\" for VALORANT.exe on the Gaming page: Windows then starts it at High priority, from " +
                "its next launch.",
            ],
            started.Problems);
        Assert.Equal("gaming.high-priority-at-launch", started.OfferedTweakId);
        Assert.Equal(3, _processes.Attempts(GamePid));
        Assert.Equal((ProcessPriority.Normal, (bool?)null, (IReadOnlyList<int>?)null),
            (_processes.PriorityOf(GamePid), _processes.EfficiencyModeOf(GamePid), _processes.CpuSetsOf(GamePid)));
        // What doesn't open the game's process still goes ahead.
        Assert.Equal(ProcessPriority.BelowNormal, _processes.PriorityOf(100));
    }

    [Fact]
    public void A_refused_change_that_isn_t_the_priority_offers_nothing_instead()
    {
        _processes.Run(Game, GamePid).Refuse(GamePid);

        var started = EngineWith(new GameProfile(Game) { KeepOutOfEfficiencyMode = true }).StartProfile(Game, GamePid);

        Assert.Equal(
            ["Windows couldn't change VALORANT's Efficiency mode: Access is denied. Some anti-cheats protect their game like this, so nothing else was tried."],
            started.Problems);
        Assert.Null(started.OfferedTweakId);
    }

    [Fact]
    public void The_registry_route_writes_only_the_PerfOptions_priority_under_the_game_s_file_name_until_undone()
    {
        var engine = NewEngine();
        var id = LaunchPriorityTweaks.HighPriorityAtLaunch.IdFor(Game);
        var perfOptions = new RegistryLocation(RegistryRoot.LocalMachine,
            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\VALORANT.exe\PerfOptions", "CpuPriorityClass");

        var applied = engine.Apply(id);
        var written = _registry.GetValue(perfOptions);
        var undone = engine.UndoTweak(id);

        Assert.True(applied.Succeeded, applied.Message);
        Assert.Equal([new RegistryTarget(perfOptions, RegistryValue.DWord(3))], Catalogue.Default.Get(id).Steps.Select(s => s.Target));
        Assert.Equal(RegistryValue.DWord(3), written);
        Assert.Equal(TakesEffect.NextGameStart, Catalogue.Default.Get(id).TakesEffect);
        Assert.True(undone.Succeeded, undone.Message);
        Assert.True(_registry.IsEmpty);
    }

    [Fact]
    public void After_a_crash_mid_game_lowered_apps_get_their_priority_back_and_closed_ones_are_skipped()
    {
        const string Spotify = @"C:\Users\Aden\AppData\Roaming\Spotify\Spotify.exe";
        _processes.Run(Game, GamePid).Run(Discord, 100).Run(Chrome, 200).Run(Spotify, 300);
        EngineWith(new GameProfile(Game) { LowerBackgroundPriority = true }).StartProfile(Game, GamePid);

        // The service dies mid-game. Chrome closes, and its process id goes to another program; Spotify closes too.
        _processes.Exit(GamePid);
        _processes.Exit(200);
        _processes.Run(@"C:\Program Files\Notepad++\notepad++.exe", 200, priority: ProcessPriority.BelowNormal);
        _processes.Exit(300);
        var recovered = NewEngine().RecoverTemporaryChanges();

        Assert.True(recovered.Succeeded, recovered.Message);
        Assert.Equal((ProcessPriority.Normal, ProcessPriority.BelowNormal), (_processes.PriorityOf(100), _processes.PriorityOf(200)));
        Assert.Empty(new ChangeJournal(_journalStore).UsersWithTemporaryChanges());
    }

    [Fact]
    public void Apps_at_another_priority_services_and_Windows_itself_are_left_as_they_are()
    {
        _processes.Run(Game, GamePid)
            .Run(@"C:\Program Files\obs-studio\bin\64bit\obs64.exe", 100, priority: ProcessPriority.High)
            .Run(@"C:\Program Files\Some Service\service.exe", 101, session: 0)
            .Run(@"C:\Windows\explorer.exe", 102)
            .Run(@"C:\Windows\System32\audiodg.exe", 103);
        var engine = EngineWith(new GameProfile(Game) { LowerBackgroundPriority = true });

        var started = engine.StartProfile(Game, GamePid);

        Assert.True(started.Succeeded, started.Message);
        Assert.Equal(
            [ProcessPriority.High, ProcessPriority.Normal, ProcessPriority.Normal, ProcessPriority.Normal],
            [.. new[] { 100, 101, 102, 103 }.Select(id => _processes.PriorityOf(id))]);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Riot Vanguard\vgtray.exe")]
    [InlineData(@"C:\Program Files\FACEIT AC\FACEIT.exe")]
    [InlineData(@"C:\Program Files (x86)\EasyAntiCheat_EOS\EasyAntiCheat_EOS.exe")]
    [InlineData(@"C:\Program Files (x86)\Common Files\BattlEye\BEService.exe")]
    [InlineData(@"C:\Program Files\EA\AC\EAAntiCheat.GameService.exe")]
    public void Anti_cheat_is_never_lowered_or_closed(string antiCheat)
    {
        _processes.Run(Game, GamePid).Run(antiCheat, 100);
        // Saved by hand or by an older version that let it in: starting still never closes it.
        _profiles.Save(User, [new GameProfile(Game) { AppsToClose = [antiCheat], LowerBackgroundPriority = true }]);

        var refused = NewEngine().SaveProfile(new GameProfile(Game) { AppsToClose = [antiCheat] });
        var started = NewEngine().StartProfile(Game, GamePid);

        Assert.False(refused.Succeeded);
        Assert.Equal($"'{antiCheat[(antiCheat.LastIndexOf('\\') + 1)..]}' is anti-cheat, so a profile never closes it or lowers its priority. The profile wasn't saved.", refused.Message);
        Assert.True(_processes.IsRunning(antiCheat));
        Assert.Equal(ProcessPriority.Normal, _processes.PriorityOf(100));
        Assert.False(started.Succeeded);
    }

    [Fact]
    public void The_game_s_own_children_are_never_lowered_or_closed()
    {
        const string Crashpad = @"C:\Games\Valorant\crashpad_handler.exe";
        const string Helper = @"C:\Games\Shared\helper.exe";
        _processes.Run(Game, GamePid).Run(Crashpad, 300, parentId: GamePid).Run(Helper, 301, parentId: 300).Run(Discord, 100);
        var engine = EngineWith(new GameProfile(Game) { AppsToClose = [Helper], LowerBackgroundPriority = true });

        var started = engine.StartProfile(Game, GamePid);

        Assert.True(_processes.IsRunning(Helper));
        Assert.Equal(
            (ProcessPriority.Normal, ProcessPriority.Normal, ProcessPriority.BelowNormal),
            (_processes.PriorityOf(300), _processes.PriorityOf(301), _processes.PriorityOf(100)));
        Assert.Equal(["helper.exe wasn't closed: the game started it, so closing it could close the game."], started.Problems);
    }

    private const string CallOfDuty = @"C:\Program Files (x86)\Call of Duty\cod.exe";
    private const string BattleNet = @"C:\Program Files (x86)\Battle.net\Battle.net.exe";
    private const string BattleNetAgent = @"C:\ProgramData\Battle.net\Agent\Agent.9012\Agent.exe";

    private void InstallCallOfDutyFromBattleNet()
    {
        const string Uninstall = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
        _games.Key($@"{Uninstall}\Call of Duty",
                ("DisplayName", "Call of Duty"), ("InstallLocation", @"C:\Program Files (x86)\Call of Duty"),
                ("UninstallString", @"""C:\ProgramData\Battle.net\Agent\Blizzard Uninstaller.exe"" --lang=enUS --uid=auks"))
            .Directory(@"C:\Program Files (x86)\Call of Duty");
    }

    [Fact]
    public void A_Battle_net_game_keeps_Battle_net_running_at_its_own_priority()
    {
        InstallCallOfDutyFromBattleNet();
        _processes.Run(CallOfDuty, GamePid).Run(BattleNet, 100).Run(BattleNetAgent, 101).Run(Discord, 102);

        var refused = NewEngine().SaveProfile(new GameProfile(CallOfDuty) { AppsToClose = [BattleNet] });
        var started = EngineWith(new GameProfile(CallOfDuty) { LowerBackgroundPriority = true }).StartProfile(CallOfDuty, GamePid);

        Assert.Equal("Call of Duty needs Battle.net running, so its profile never closes Battle.net.exe or lowers its priority. The profile wasn't saved.", refused.Message);
        Assert.True(started.Succeeded, started.Message);
        Assert.Equal(
            (ProcessPriority.Normal, ProcessPriority.Normal, ProcessPriority.BelowNormal),
            (_processes.PriorityOf(100), _processes.PriorityOf(101), _processes.PriorityOf(102)));
    }

    [Fact]
    public void Other_games_may_close_Battle_net()
    {
        _processes.Run(Game, GamePid).Run(BattleNet, 100);

        var started = EngineWith(new GameProfile(Game) { AppsToClose = [BattleNet] }).StartProfile(Game, GamePid);

        Assert.True(started.Succeeded, started.Message);
        Assert.False(_processes.IsRunning(BattleNet));
    }
}
