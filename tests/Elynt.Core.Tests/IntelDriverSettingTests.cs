using Elynt.Core.Drivers;
using Elynt.Core.Journal;
using Elynt.Core.Profiles;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests;

/// <summary>
/// Intel's driver settings as tweaks, through the Engine's commands on fake IGCL 3D features: for all games and per
/// game, undo in each form, Intel Graphics Software's own changes, per-game profiles from what the driver reports
/// live, and where they show.
/// </summary>
public class IntelDriverSettingTests
{
    private const string Game = @"C:\Games\Shooter\shooter.exe";

    private readonly FakeIntel3dFeatures _intel = new();
    private readonly FakeRegistry _registry = new();
    private readonly FakeSystemInfo _system = new() { Hardware = HardwareTraits.IntelGpu | HardwareTraits.IntelCpu };
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeDriverInventory _drivers = new();

    private static string LowLatency => IntelDriverTweaks.LowLatencyOn.Id;

    private static string LowLatencyFor(string game) => IntelDriverTweaks.LowLatencyForGame.IdFor(game);

    [Fact]
    public void Low_latency_for_all_games_sets_Intels_global_value_and_undo_puts_the_earlier_one_back()
    {
        var engine = NewEngine();

        var on = engine.Apply(LowLatency);

        Assert.True(on.Succeeded, on.Message);
        Assert.Equal(IntelIgclSettings.LowLatencyOn, _intel.ValueIn(IntelIgclSettings.LowLatency));
        Assert.Equal(TweakState.On, on.Tweak!.State);

        var off = engine.UndoTweak(LowLatency);

        Assert.True(off.Succeeded, off.Message);
        Assert.Equal(0u, _intel.ValueIn(IntelIgclSettings.LowLatency));
    }

    [Fact]
    public void Low_latency_for_a_game_goes_in_its_own_settings_by_file_name_and_keeps_its_other_values_from_all_games()
    {
        _intel.SetInIntelApp(IntelIgclSettings.FrameLimit, 120);
        var engine = NewEngine();

        var on = engine.Apply(LowLatencyFor(Game));

        Assert.True(on.Succeeded, on.Message);
        Assert.Equal(TweakState.On, on.Tweak!.State);
        Assert.Equal(IntelIgclSettings.LowLatencyOn, _intel.ValueIn(IntelIgclSettings.LowLatency, Game));
        Assert.Equal(120u, _intel.ValueIn(IntelIgclSettings.FrameLimit, Game));
        Assert.Equal(0u, _intel.ValueIn(IntelIgclSettings.LowLatency));
        Assert.Contains($"{IntelIgclSettings.LowLatency} shooter.exe={IntelIgclSettings.LowLatencyOn}", _intel.Sets);
    }

    [Fact]
    public void Undoing_a_value_for_a_game_sends_the_game_back_to_the_settings_for_all_games()
    {
        var before = _intel.Describe();
        var engine = NewEngine();
        engine.Apply(LowLatencyFor(Game));

        var off = engine.UndoTweak(LowLatencyFor(Game));

        Assert.True(off.Succeeded, off.Message);
        Assert.Equal(before, _intel.Describe());
        // A later change for all games reaches the game again.
        _intel.SetInIntelApp(IntelIgclSettings.LowLatency, IntelIgclSettings.LowLatencyOn);
        Assert.Equal(IntelIgclSettings.LowLatencyOn, _intel.ValueIn(IntelIgclSettings.LowLatency, Game));
    }

    [Fact]
    public void Undo_puts_back_the_value_a_game_had_in_its_own_settings_from_Intel_Graphics_Software()
    {
        _intel.SetInIntelApp(IntelIgclSettings.LowLatency, 2, Game);
        _intel.SetInIntelApp(IntelIgclSettings.FrameLimit, 90, Game);
        var before = _intel.Describe();
        var engine = NewEngine();

        engine.Apply(LowLatencyFor(Game));
        var off = engine.UndoTweak(LowLatencyFor(Game));

        Assert.True(off.Succeeded, off.Message);
        Assert.Equal(before, _intel.Describe());
        Assert.Equal(2u, _intel.ValueIn(IntelIgclSettings.LowLatency, Game));
        // The game keeps its own settings: a change for all games doesn't reach it.
        _intel.SetInIntelApp(IntelIgclSettings.FrameLimit, 60);
        Assert.Equal(90u, _intel.ValueIn(IntelIgclSettings.FrameLimit, Game));
    }

    [Fact]
    public void A_game_keeps_its_own_settings_while_another_of_the_apps_values_is_on_them()
    {
        var engine = NewEngine();
        var vsync = IntelDriverTweaks.VerticalSyncOffForGame.IdFor(Game);
        engine.Apply(LowLatencyFor(Game));
        engine.Apply(vsync);

        engine.UndoTweak(LowLatencyFor(Game));

        Assert.Equal(0u, _intel.ValueIn(IntelIgclSettings.LowLatency, Game));
        Assert.Equal(IntelIgclSettings.FlipModeVsyncOff, _intel.ValueIn(IntelIgclSettings.GamingFlipModes, Game));
        Assert.Equal(TweakState.On, engine.ListTweaks().Single(t => t.Id == vsync).State);

        var off = engine.UndoTweak(vsync);

        Assert.True(off.Succeeded, off.Message);
        Assert.Equal(IntelIgclSettings.UseGlobal, _intel.Get(IntelIgclSettings.GlobalOrPerApp, "shooter.exe"));
    }

    [Fact]
    public void A_value_set_in_Intel_Graphics_Software_shows_as_already_set_with_nothing_of_the_apps_to_undo()
    {
        _intel.SetInIntelApp(IntelIgclSettings.LowLatency, IntelIgclSettings.LowLatencyOn);

        var view = NewEngine().ListTweaks().Single(t => t.Id == LowLatency);

        Assert.Equal((TweakState.On, true, false), (view.State, view.AlreadySet, view.CanUndo));
    }

    [Fact]
    public void A_later_change_in_Intel_Graphics_Software_is_drift_and_undo_leaves_it_alone()
    {
        var engine = NewEngine();
        engine.Apply(LowLatencyFor(Game));
        _intel.SetInIntelApp(IntelIgclSettings.LowLatency, 2, Game);

        var drift = engine.CheckDrift();
        var off = engine.UndoTweak(LowLatencyFor(Game));

        Assert.Contains(drift.Drifted, d => d.TweakId == LowLatencyFor(Game));
        Assert.False(off.Succeeded);
        Assert.Contains("Intel's own app", off.Message);
        Assert.Equal(2u, _intel.ValueIn(IntelIgclSettings.LowLatency, Game));
    }

    [Fact]
    public void A_setting_the_driver_reports_as_live_can_go_in_a_per_game_profile_and_comes_off_when_the_game_closes()
    {
        var engine = NewEngine();

        var view = engine.ListTweaks().Single(t => t.Id == LowLatency);
        var saved = engine.SaveProfile(new GameProfile(Game) { TweakIds = [LowLatency] });
        var started = engine.StartProfile(Game, 4242);

        Assert.Equal((true, TakesEffect.Usual), (view.ProfileEligible, view.TakesEffect));
        Assert.True(saved.Succeeded, saved.Message);
        Assert.True(started.Succeeded, started.Message);
        Assert.Equal(IntelIgclSettings.LowLatencyOn, _intel.ValueIn(IntelIgclSettings.LowLatency, Game));

        Assert.True(engine.StopProfile(Game).Succeeded);
        Assert.Equal(0u, _intel.ValueIn(IntelIgclSettings.LowLatency, Game));
    }

    [Fact]
    public void A_setting_the_driver_doesnt_report_as_live_takes_effect_when_a_game_next_starts_and_stays_out_of_profiles()
    {
        _intel.Live(IntelIgclSettings.LowLatency, false);
        var engine = NewEngine();

        var view = engine.ListTweaks().Single(t => t.Id == LowLatency);
        var saved = engine.SaveProfile(new GameProfile(Game) { TweakIds = [LowLatency] });

        Assert.Equal((false, TakesEffect.NextGameStart), (view.ProfileEligible, view.TakesEffect));
        Assert.False(saved.Succeeded);
        Assert.Contains("the next time a game starts", saved.Message);
    }

    [Fact]
    public void A_profile_skips_a_setting_the_driver_stopped_reporting_as_live_after_the_profile_was_saved()
    {
        var engine = NewEngine();
        Assert.True(engine.SaveProfile(new GameProfile(Game) { TweakIds = [LowLatency] }).Succeeded);
        // A driver update no longer applies it to a running game.
        _intel.Live(IntelIgclSettings.LowLatency, false);

        var started = engine.StartProfile(Game, 4242);

        Assert.False(started.Succeeded);
        Assert.Contains(started.Problems, problem => problem.Contains("the next time a game starts", StringComparison.Ordinal));
        Assert.Equal(0u, _intel.ValueIn(IntelIgclSettings.LowLatency));
    }

    [Fact]
    public void A_value_for_one_game_never_goes_in_a_profile_and_its_row_says_when_it_takes_effect()
    {
        _intel.Live(IntelIgclSettings.GamingFlipModes, true);
        var engine = NewEngine();
        engine.Apply(LowLatencyFor(Game));

        var tweaks = engine.ListTweaks();
        var forGame = tweaks.Single(t => t.Id == LowLatencyFor(Game));
        var template = tweaks.Single(t => t.Id == IntelDriverTweaks.LowLatencyForGame.Id);

        Assert.Equal((false, TakesEffect.Usual, false), (forGame.ProfileEligible, forGame.TakesEffect, forGame.AllGames));
        Assert.Equal((false, true), (template.ProfileEligible, template.PerGame));
        Assert.False(engine.SaveProfile(new GameProfile(Game) { TweakIds = [LowLatencyFor(Game)] }).Succeeded);
    }

    // ---- helpers ----

    private DriverAdapters Drivers() => new(_drivers, [], Path.GetTempPath(), new FakeDownloader(), new FakeSignatureVerifier(), new FakeInstallerRunner());

    private Engine NewEngine() => new(Catalogue.Default, Adapters(), _journal, "S-1-5-21-test");

    private SystemAdapters Adapters() => new(_registry, _system, Drivers: Drivers())
    {
        DriverSettings = [new IntelDriverSettings(_intel)],
    };
}
