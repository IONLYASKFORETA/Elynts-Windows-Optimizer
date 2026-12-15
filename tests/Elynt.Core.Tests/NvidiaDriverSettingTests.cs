using Elynt.Core.Drift;
using Elynt.Core.Drivers;
using Elynt.Core.Journal;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests;

/// <summary>
/// NVIDIA's driver settings as tweaks, through the Engine's commands on a fake NVAPI DRS: for all games and per game,
/// undo in each form, the NVIDIA app's own changes, and where they show.
/// </summary>
public class NvidiaDriverSettingTests
{
    private const string Game = @"C:\Games\Shooter\shooter.exe";

    private readonly FakeNvidiaDrs _drs = new();
    private readonly FakeRegistry _registry = new();
    private readonly FakeSystemInfo _system = new() { Hardware = HardwareTraits.NvidiaGpu | HardwareTraits.AmdCpu | HardwareTraits.VrrDisplay };
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeDriverInventory _drivers = new();

    private static string LowLatency => GpuDriverTweaks.NvidiaLowLatencyOn.Id;

    private static string LowLatencyFor(string game) => GpuDriverTweaks.NvidiaLowLatencyForGame.IdFor(game);

    [Fact]
    public void Low_latency_mode_for_all_games_sets_the_global_profile_and_undo_leaves_it_inherited_again()
    {
        var engine = NewEngine();

        var on = engine.Apply(LowLatency);

        Assert.True(on.Succeeded, on.Message);
        Assert.Equal((1u, FakeNvidiaDrs.Global), _drs.ValueIn(NvidiaDrsSettings.PrerenderLimit));
        Assert.Equal(TweakState.On, on.Tweak!.State);

        var off = engine.UndoTweak(LowLatency);

        Assert.True(off.Succeeded, off.Message);
        Assert.Equal((0u, "driver default"), _drs.ValueIn(NvidiaDrsSettings.PrerenderLimit));
    }

    [Fact]
    public void Undo_puts_back_the_value_set_in_the_NVIDIA_app_before()
    {
        _drs.SetInNvidiaApp(NvidiaDrsSettings.PrerenderLimit, 3);
        var engine = NewEngine();

        engine.Apply(LowLatency);
        var off = engine.UndoTweak(LowLatency);

        Assert.True(off.Succeeded, off.Message);
        Assert.Equal((3u, FakeNvidiaDrs.Global), _drs.ValueIn(NvidiaDrsSettings.PrerenderLimit));
    }

    [Fact]
    public void Undo_puts_back_NVIDIAs_own_value_for_a_game_it_ships_a_profile_for_and_keeps_that_profile()
    {
        _drs.Predefine(NvidiaDrsSettings.PrerenderLimit, 2, Game);
        var profiles = _drs.Profiles;
        var engine = NewEngine();

        var on = engine.Apply(LowLatencyFor(Game));
        Assert.True(on.Succeeded, on.Message);
        Assert.Equal(1u, _drs.ValueIn(NvidiaDrsSettings.PrerenderLimit, Game).Value);

        var off = engine.UndoTweak(LowLatencyFor(Game));

        Assert.True(off.Succeeded, off.Message);
        Assert.Equal((2u, "NVIDIA: shooter.exe (NVIDIA's value)"), _drs.ValueIn(NvidiaDrsSettings.PrerenderLimit, Game));
        Assert.Equal(profiles, _drs.Profiles);
    }

    [Fact]
    public void A_game_with_no_NVIDIA_profile_gets_one_from_the_app_which_undo_deletes_again()
    {
        var engine = NewEngine();

        engine.Apply(LowLatencyFor(Game));

        Assert.Contains($"{NvidiaDriverSettings.ProfilePrefix}{Game} [{Game}]", _drs.Profiles);
        Assert.Equal(0u, _drs.ValueIn(NvidiaDrsSettings.PrerenderLimit).Value);

        var off = engine.UndoTweak(LowLatencyFor(Game));

        Assert.True(off.Succeeded, off.Message);
        Assert.Equal([$"{FakeNvidiaDrs.Global} []"], _drs.Profiles);
    }

    [Fact]
    public void The_apps_profile_for_a_game_stays_while_another_of_its_settings_is_on_it()
    {
        var engine = NewEngine();
        var threaded = GpuDriverTweaks.NvidiaThreadedOptimizationForGame.IdFor(Game);
        engine.Apply(LowLatencyFor(Game));
        engine.Apply(threaded);

        engine.UndoTweak(LowLatencyFor(Game));

        Assert.Contains($"{NvidiaDriverSettings.ProfilePrefix}{Game} [{Game}]", _drs.Profiles);
        Assert.Equal(1u, _drs.ValueIn(NvidiaDrsSettings.ThreadedOptimization, Game).Value);

        engine.UndoTweak(threaded);

        Assert.Equal([$"{FakeNvidiaDrs.Global} []"], _drs.Profiles);
    }

    [Fact]
    public void A_profile_the_user_made_in_the_NVIDIA_app_is_never_deleted()
    {
        _drs.SetInNvidiaApp(NvidiaDrsSettings.FrameRateLimiter, 90, Game);
        var profiles = _drs.Profiles;
        var engine = NewEngine();

        engine.Apply(LowLatencyFor(Game));
        engine.UndoTweak(LowLatencyFor(Game));

        Assert.Equal(profiles, _drs.Profiles);
        Assert.Equal((0u, "driver default"), _drs.ValueIn(NvidiaDrsSettings.PrerenderLimit, Game));
        Assert.Equal(90u, _drs.ValueIn(NvidiaDrsSettings.FrameRateLimiter, Game).Value);
    }

    [Fact]
    public void A_value_set_in_the_NVIDIA_app_shows_as_already_set_with_nothing_of_the_apps_to_undo()
    {
        _drs.SetInNvidiaApp(NvidiaDrsSettings.PrerenderLimit, 1);

        var view = NewEngine().ListTweaks().Single(t => t.Id == LowLatency);

        Assert.Equal((TweakState.On, true, false), (view.State, view.AlreadySet, view.CanUndo));
    }

    [Fact]
    public void A_change_made_in_the_NVIDIA_app_a_moment_before_the_apps_own_change_is_kept()
    {
        var engine = NewEngine();
        engine.ListTweaks();
        // The NVIDIA app saves its own change after the app last read the driver's settings.
        _drs.SetInNvidiaApp(NvidiaDrsSettings.FrameRateLimiter, 120);

        engine.Apply(LowLatency);

        Assert.Equal(120u, _drs.ValueIn(NvidiaDrsSettings.FrameRateLimiter).Value);
        Assert.Equal(1u, _drs.ValueIn(NvidiaDrsSettings.PrerenderLimit).Value);
    }

    [Fact]
    public void A_later_change_in_the_NVIDIA_app_is_drift_and_undo_leaves_it_alone()
    {
        var engine = NewEngine();
        engine.Apply(LowLatency);
        _drs.SetInNvidiaApp(NvidiaDrsSettings.PrerenderLimit, 3);

        var drift = engine.CheckDrift();
        var off = engine.UndoTweak(LowLatency);

        Assert.Contains(drift.Drifted, d => d.TweakId == LowLatency);
        Assert.False(off.Succeeded);
        Assert.Contains("NVIDIA's own app", off.Message);
        Assert.Equal(3u, _drs.ValueIn(NvidiaDrsSettings.PrerenderLimit).Value);
    }

    [Fact]
    public void Nothing_from_the_graphics_driver_shows_on_a_PC_without_an_NVIDIA_driver()
    {
        var engine = new Engine(Catalogue.Default, new SystemAdapters(_registry, _system), _journal, "S-1-5-21-test");

        var tweaks = engine.ListTweaks();

        Assert.DoesNotContain(tweaks, t => t.Group?.StartsWith(GpuDriverTweaks.Group, StringComparison.Ordinal) == true);
        Assert.DoesNotContain(tweaks, t => t.Id == GpuDriverTweaks.NvidiaLowLatencyForGame.Id);
        Assert.False(engine.Apply(LowLatency).Succeeded);
    }

    [Fact]
    public void The_settings_sit_in_a_graphics_driver_group_named_after_the_NVIDIA_card()
    {
        _drivers.Adapters =
        [
            new DisplayAdapter("AMD Radeon(TM) Graphics", @"PCI\VEN_1002&DEV_164E", "31.0.24033.1003"),
            new DisplayAdapter("NVIDIA GeForce RTX 4070", @"PCI\VEN_10DE&DEV_2786", "32.0.15.9174"),
        ];

        var tweaks = NewEngine().ListTweaks();

        Assert.Equal("Graphics driver · NVIDIA GeForce RTX 4070", tweaks.Single(t => t.Id == LowLatency).Group);
        Assert.Equal("Graphics driver · NVIDIA GeForce RTX 4070", tweaks.Single(t => t.Id == GpuDriverTweaks.NvidiaLowLatencyForGame.Id).Group);
    }

    [Fact]
    public void Without_the_cards_name_the_group_is_named_after_its_maker()
    {
        var view = NewEngine().ListTweaks().Single(t => t.Id == LowLatency);

        Assert.Equal("Graphics driver · NVIDIA", view.Group);
    }

    [Fact]
    public void A_setting_for_all_games_and_one_for_a_game_both_say_they_take_effect_when_a_game_next_starts()
    {
        var engine = NewEngine();
        engine.Apply(LowLatencyFor(Game));

        var tweaks = engine.ListTweaks();
        var allGames = tweaks.Single(t => t.Id == LowLatency);
        var template = tweaks.Single(t => t.Id == GpuDriverTweaks.NvidiaLowLatencyForGame.Id);
        var forGame = tweaks.Single(t => t.Id == LowLatencyFor(Game));

        Assert.Equal((TakesEffect.NextGameStart, true), (allGames.TakesEffect, allGames.AllGames));
        Assert.Equal((TakesEffect.NextGameStart, false, true), (template.TakesEffect, template.AllGames, template.PerGame));
        Assert.Equal((TakesEffect.NextGameStart, false, TweakState.On), (forGame.TakesEffect, forGame.AllGames, forGame.State));
    }

    [Fact]
    public void No_NVIDIA_setting_can_go_in_a_per_game_profile_because_the_driver_reads_it_when_the_game_starts()
    {
        var saved = NewEngine().SaveProfile(new Core.Profiles.GameProfile(Game) { TweakIds = [LowLatency] });

        Assert.False(saved.Succeeded);
        Assert.Contains("the next time a game starts", saved.Message);
    }

    [Fact]
    public void Low_latency_modes_details_say_to_turn_on_Reflex_in_games_that_offer_it()
    {
        var view = NewEngine().ListTweaks().Single(t => t.Id == LowLatency);

        Assert.Contains("turn Reflex on in the game's own settings instead", view.WhatItDoes);
    }

    [Fact]
    public void The_latency_frame_cap_and_sync_settings_are_situational_and_the_rest_possible_placebo()
    {
        var tweaks = NewEngine().ListTweaks().Where(t => t.Id.StartsWith("gaming.nvidia-", StringComparison.Ordinal) && !t.PerGame).ToList();

        Assert.Equal(
            ["Low Latency Mode: On", "Max frame rate: 60 fps", "Max frame rate: 117 fps", "Max frame rate: 141 fps", "Max frame rate: 162 fps",
             "Max frame rate: 237 fps", "Vertical sync: Off", "Vertical sync: On", "G-SYNC: fullscreen and windowed", "G-SYNC: off",
             "Preferred refresh rate: Highest available"],
            tweaks.Where(t => t.Tier == EvidenceTier.Situational).Select(t => t.Name));
        Assert.Equal(
            ["Power management: Prefer maximum performance", "Texture filtering: High performance", "Threaded optimization: On", "Shader cache: 100 GB"],
            tweaks.Where(t => t.Tier == EvidenceTier.PossiblePlacebo).Select(t => t.Name));
    }

    [Fact]
    public void A_frame_cap_is_picked_from_common_caps_and_the_default_takes_the_cap_off_again()
    {
        var engine = NewEngine();

        engine.Choose(GpuDriverTweaks.NvidiaMaxFrameRateChoice.Id, GpuDriverTweaks.NvidiaMaxFrameRate141.Id);
        var other = engine.Choose(GpuDriverTweaks.NvidiaMaxFrameRateChoice.Id, GpuDriverTweaks.NvidiaMaxFrameRate162.Id);

        Assert.True(other.Succeeded, other.Message);
        Assert.Equal((162u, FakeNvidiaDrs.Global), _drs.ValueIn(NvidiaDrsSettings.FrameRateLimiter));

        var none = engine.Choose(GpuDriverTweaks.NvidiaMaxFrameRateChoice.Id, null);

        Assert.True(none.Succeeded, none.Message);
        Assert.Equal((0u, "driver default"), _drs.ValueIn(NvidiaDrsSettings.FrameRateLimiter));
    }

    [Fact]
    public void A_frame_cap_can_be_set_for_one_game_and_another_cap_for_it_takes_the_place_of_the_first()
    {
        var engine = NewEngine();
        var cap141 = GpuDriverTweaks.NvidiaMaxFrameRate141ForGame.IdFor(Game);
        var cap117 = GpuDriverTweaks.NvidiaMaxFrameRate117ForGame.IdFor(Game);

        var first = engine.Apply(cap141);

        Assert.True(first.Succeeded, first.Message);
        Assert.Equal(141u, _drs.ValueIn(NvidiaDrsSettings.FrameRateLimiter, Game).Value);
        Assert.Equal(0u, _drs.ValueIn(NvidiaDrsSettings.FrameRateLimiter).Value);

        var second = engine.Apply(cap117);

        Assert.True(second.Succeeded, second.Message);
        Assert.EndsWith("It takes the place of \"Max frame rate: 141 fps for a game: shooter.exe\", so the app undid that change first.", second.Message);
        Assert.Equal(117u, _drs.ValueIn(NvidiaDrsSettings.FrameRateLimiter, Game).Value);
        // The first cap's row goes: nothing of the app's is left to undo for it.
        var tweaks = NewEngine().ListTweaks();
        Assert.DoesNotContain(tweaks, t => t.Id == cap141);
        Assert.Equal(TweakState.On, tweaks.Single(t => t.Id == cap117).State);

        Assert.True(engine.UndoTweak(cap117).Succeeded);
        // Nothing of the app's is left on the game, so the profile the app made for it goes.
        Assert.Equal([$"{FakeNvidiaDrs.Global} []"], _drs.Profiles);
    }

    [Fact]
    public void G_SYNC_can_be_turned_off_for_one_game_with_the_drivers_own_per_game_setting()
    {
        var engine = NewEngine();
        var off = GpuDriverTweaks.NvidiaGsyncOffForGame.IdFor(Game);

        var made = engine.Apply(off);

        Assert.True(made.Succeeded, made.Message);
        Assert.Equal(NvidiaDrsSettings.GsyncForGameOff, _drs.ValueIn(NvidiaDrsSettings.GsyncForGame, Game).Value);
        // Every other game keeps G-SYNC as it was.
        Assert.Equal(1u, _drs.ValueIn(NvidiaDrsSettings.GsyncMode).Value);
        Assert.True(engine.UndoTweak(off).Succeeded);
        Assert.Equal([$"{FakeNvidiaDrs.Global} []"], _drs.Profiles);
    }

    [Fact]
    public void The_frame_cap_and_G_SYNC_are_offered_per_game_beside_the_other_per_game_settings()
    {
        var perGame = NewEngine().ListTweaks().Where(t => t.Id.StartsWith("gaming.nvidia-", StringComparison.Ordinal) && t.PerGame).ToList();

        Assert.Equal(
            ["Low Latency Mode: On for a game", "Max frame rate: 60 fps for a game", "Max frame rate: 117 fps for a game",
             "Max frame rate: 141 fps for a game", "Max frame rate: 162 fps for a game", "Max frame rate: 237 fps for a game",
             "Vertical sync: Off for a game", "G-SYNC: off for a game", "Highest refresh rate for a game"],
            perGame.Where(t => t.Tier == EvidenceTier.Situational).Select(t => t.Name));
        Assert.All(perGame, t => Assert.Equal(TakesEffect.NextGameStart, t.TakesEffect));
    }

    [Fact]
    public void A_setting_for_all_games_is_a_whole_PC_change_another_administrator_can_undo()
    {
        NewEngine().Apply(LowLatency);
        var other = new Engine(Catalogue.Default, Adapters(), _journal, "S-1-5-21-other");

        var change = Assert.Single(other.ListHistory(), c => c.TweakId == LowLatency);
        var undone = other.UndoChange(change.Id);

        Assert.True(undone.Succeeded, undone.Message);
        Assert.Equal(0u, _drs.ValueIn(NvidiaDrsSettings.PrerenderLimit).Value);
    }

    [Fact]
    public void After_a_graphics_driver_install_the_drift_check_is_a_full_one_and_finds_settings_the_install_reset()
    {
        _drivers.Adapters = [new DisplayAdapter("NVIDIA GeForce RTX 3080", @"PCI\VEN_10DE&DEV_2206", "32.0.15.9174")];
        var engine = NewEngine();
        engine.Apply(LowLatency);
        engine.CheckDrift();
        Assert.Equal(DriftCheckKind.Quick, engine.CheckDrift().Kind);

        // The NVIDIA driver is updated outside the app, and the install resets what was set by hand.
        _drivers.Adapters = [_drivers.Adapters[0] with { DriverVersion = "32.0.15.9186" }];
        _drs.DriverReinstalled();
        var drift = engine.CheckDrift();

        Assert.Equal(DriftCheckKind.Full, drift.Kind);
        Assert.Contains(drift.Drifted, d => d.TweakId == LowLatency);
        Assert.Equal(DriftCheckKind.Quick, engine.CheckDrift().Kind);
    }

    // ---- helpers ----

    private DriverAdapters Drivers() => new(_drivers, [], Path.GetTempPath(), new FakeDownloader(), new FakeSignatureVerifier(), new FakeInstallerRunner());

    private Engine NewEngine() => new(Catalogue.Default, Adapters(), _journal, "S-1-5-21-test");

    private SystemAdapters Adapters() => new(_registry, _system, Drivers: Drivers())
    {
        DriverSettings = [new NvidiaDriverSettings(_drs)],
    };
}
