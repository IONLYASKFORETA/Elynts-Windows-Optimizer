using Elynt.Core.Checks;
using Elynt.Core.Drivers;
using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Profiles;
using Elynt.Core.Sensors;
using Elynt.Core.Tests.Measuring;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tuning;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Time.Testing;

namespace Elynt.Core.Tests.Checks;

/// <summary>
/// The checks that run during a game: the service samples scripted sensors, GPU drivers and Windows' event log beside
/// the game's play session, and what the PC checks, the Results report and the tray notes say once the game closes,
/// read back through the Engine's commands.
/// </summary>
public sealed partial class InGameCheckTests : IDisposable
{
    private const string User = "S-1-5-21-test";
    private const string Cs2 = @"C:\Steam\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe";
    private const string Rtx = "NVIDIA GeForce RTX 3080";

    /// <summary>The game's name, from its .exe, as it was added by hand.</summary>
    private const string Name = "cs2";
    private const int Game = 100;

    private readonly FakeGameSources _pc = new FakeGameSources().File(Cs2);
    private readonly FakeSystemInfo _windows = new();
    private readonly InMemoryGameStore _gameStore = new();
    private readonly InMemorySessionStore _sessions = new();
    private readonly InMemoryPlayCheckStore _playChecks = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly ProfileNotes _notes = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessEvents _events = new();
    private readonly FakeFrameCapture _capture = new();
    private readonly FakeNvml _nvml = new();
    private readonly FakeNvidiaPerfDecrease _nvapi = new();
    private readonly FakeGpuSpeed _otherGpus = new();
    private readonly FakeSensorSource _gpuSensors = new("NVIDIA NVML");
    private readonly FakeSensorSource _windowsSensors = new("Windows");
    private readonly FakeCpuSpeedLimits _eventLog = new();
    private readonly FakeNvml.Card _card;
    private readonly SessionRecorder _recorder;

    public InGameCheckTests()
    {
        _card = _nvml.Add(Rtx);
        _nvapi.Flags.Add(0);
        Busy(temperature: 70, clock: 1900);
        _recorder = new SessionRecorder(_events, _capture, _ => Engine, _clock,
            play: new PlayAdapters([_gpuSensors, _windowsSensors], [new NvidiaGpuSpeed(_nvml, _nvapi), _otherGpus], _eventLog)
            {
                GpuUse = _gpuUse,
                Power = _power,
                Memory = _memory,
                Programs = _programs,
            });
        Assert.True(Engine.AddGame(Cs2).Succeeded);
    }

    public void Dispose() => _recorder.Dispose();

    private Engine Engine => new(
        Catalogue.Default,
        new SystemAdapters(new FakeRegistry(), _windows, Games: _pc),
        _journal,
        User,
        clock: _clock,
        gameStore: _gameStore,
        sessions: _sessions,
        profileNotes: _notes,
        playChecks: _playChecks);

    /// <summary>The RTX 3080 hard at work, held at its power limit as every card is at full load.</summary>
    private void Busy(int temperature, int clock, ulong reasons = NvmlClocksEvent.SwPowerCap)
    {
        _card.Readings = new NvmlReadings(TemperatureC: temperature, GraphicsClockMHz: clock, UtilizationPercent: 97);
        _card.ClocksEventReasons = reasons;
    }

    /// <summary>Counter-Strike 2 starts, its frames playing out over <paramref name="length"/>.</summary>
    private void Start(TimeSpan length)
    {
        _capture.Next(FakeFrameCapture.Steady(100, length));
        _events.Start(Game, Cs2, User);
    }

    /// <summary>The game goes on for a while, after <paramref name="set"/> changes what the sensors and drivers say.</summary>
    private void Playing(TimeSpan length, Action? set = null)
    {
        set?.Invoke();
        _clock.Advance(length);
    }

    private void Close() => _events.Exit(Game);

    /// <summary>One check's row on PC checks, as the page lists it now.</summary>
    private CheckView Row(CheckDefinition check) =>
        Engine.ListChecks(new DesktopReadings(null)).Checks.Single(row => row.CheckId == check.Id);

    private static TimeSpan Minutes(double minutes) => TimeSpan.FromMinutes(minutes);

    /// <summary>The processor at a clock and load, as Windows' counters give them.</summary>
    private void Cpu(double clock, double load) => _windowsSensors.Readings =
    [
        new(SensorIds.CpuLoad, "CPU load", SensorKind.Load, load, "%"),
        new(SensorIds.CpuClock, "CPU clock", SensorKind.Clock, clock, "MHz"),
    ];

    /// <summary>The RTX 3080's temperature and clock, as v1's NVML sensor source gives them.</summary>
    private void GpuSensors(double temperature, double clock) => _gpuSensors.Readings =
    [
        new("nvidia0.temperature", $"{Rtx} temperature", SensorKind.Temperature, temperature, "°C"),
        new("nvidia0.clock", $"{Rtx} clock", SensorKind.Clock, clock, "MHz"),
        new("nvidia0.load", $"{Rtx} load", SensorKind.Load, 97, "%"),
    ];

    /// <summary>An AMD card in place of the NVIDIA one, its temperature range topping out at 100 °C.</summary>
    private void Amd(int temperature, int clock)
    {
        _nvml.UnavailableReason = "No NVIDIA driver.";
        _otherGpus.Cards.Clear();
        _otherGpus.Cards.Add(new GpuSpeedReading("amd:1", "AMD Radeon RX 7800 XT", GpuVendor.Amd, GpuSlowdowns.None,
            temperature, HottestC: 100, ClockMHz: clock, LoadPercent: 98));
    }

    [Fact]
    public void Heat_throttling_for_a_good_part_of_the_game_is_a_finding_once_the_game_closes_and_not_before()
    {
        Start(Minutes(10));
        Playing(Minutes(6));
        Playing(Minutes(4), () => Busy(87, 1500, reasons: NvmlClocksEvent.SwPowerCap | NvmlClocksEvent.SwThermalSlowdown));

        var midGame = Row(PlayChecks.GpuThrottling);
        Close();
        var row = Row(PlayChecks.GpuThrottling);

        Assert.Equal(CheckState.CantTell, midGame.State);
        Assert.Equal(
            (CheckState.Found, $"{Rtx} throttled from heat in {Name}", "It slowed down to cool for 40% of the time it was busy, at up to 87 °C."),
            (row.State, row.Title, row.Line));
    }

    [Fact]
    public void Its_power_limit_and_idle_moments_are_not_throttling()
    {
        Start(Minutes(10));
        Playing(Minutes(7));
        // Idle in a menu, where even its heat reason doesn't count.
        Playing(Minutes(3), () => Busy(60, 300, reasons: NvmlClocksEvent.GpuIdle | NvmlClocksEvent.SwThermalSlowdown));
        Close();

        var row = Row(PlayChecks.GpuThrottling);

        Assert.Equal((CheckState.Ok, "No throttling in your last game"), (row.State, row.Title));
        Assert.Contains("Held at its power limit in 84 of them, which is normal at full load.", row.WhatItRead);
    }

    [Theory]
    [InlineData(10, 0.5)] // Half a minute: under a minute in all.
    [InlineData(30, 2.5)] // Two and a half minutes of half an hour: under a tenth of the game.
    public void A_short_blip_of_throttling_is_not_a_finding(double minutes, double hot)
    {
        Start(Minutes(minutes));
        Playing(Minutes(minutes - hot));
        Playing(Minutes(hot), () => Busy(88, 1400, reasons: NvmlClocksEvent.HwThermalSlowdown));
        Close();

        Assert.Equal(CheckState.Ok, Row(PlayChecks.GpuThrottling).State);
    }

    [Fact]
    public void A_missing_power_cable_is_found_and_told_in_the_tray_once_after_the_game_closes()
    {
        Start(Minutes(10));
        Playing(Minutes(10), () => _nvapi.Flags[0] = FakeNvidiaPerfDecrease.InsufficientPower);
        var midGame = _notes.Take(User);
        Close();

        var row = Row(PlayChecks.GpuThrottling);
        var note = Assert.Single(_notes.Take(User), n => n.Kind == ProfileNoteKind.Finding);

        Assert.Empty(midGame);
        Assert.Equal((CheckState.Found, $"{Rtx} is missing a power cable"), (row.State, row.Title));
        Assert.Equal((ProfileNoteKind.Finding, $"{Rtx} is missing a power cable", row.Key), (note.Kind, note.Title, note.CheckKey));
        Assert.Empty(_notes.Take(User));
    }

    [Fact]
    public void Once_the_game_closes_the_window_is_told_to_run_its_PC_checks_again_with_nothing_to_show()
    {
        Start(Minutes(10));
        Playing(Minutes(10));
        var midGame = _notes.Take(User);
        Close();

        var note = Assert.Single(_notes.Take(User));

        Assert.Empty(midGame);
        // Its findings, if any, are on PC checks now: a window left open, or in the tray, lists them once it reads them again.
        Assert.Equal((ProfileNoteKind.PlayChecked, "cs2"), (note.Kind, note.Title));
    }

    [Theory]
    [InlineData(3)] // 30% of the game: heavy.
    [InlineData(1.5)] // 15%: a finding, but not one for the tray.
    public void Heavy_heat_throttling_is_told_in_the_tray_and_lighter_heat_only_on_PC_checks(double hot)
    {
        Start(Minutes(10));
        Playing(Minutes(10 - hot));
        Playing(Minutes(hot), () => Busy(89, 1450, reasons: NvmlClocksEvent.SwPowerCap | NvmlClocksEvent.SwThermalSlowdown));
        Close();

        var notes = _notes.Take(User);

        Assert.Equal(CheckState.Found, Row(PlayChecks.GpuThrottling).State);
        Assert.Equal(hot >= 2.5 ? 1 : 0, notes.Count(n => n.Kind == ProfileNoteKind.Finding));
    }

    [Fact]
    public void On_AMD_a_card_near_the_top_of_its_temperature_range_with_falling_clocks_throttles_from_heat()
    {
        Start(Minutes(10));
        Playing(Minutes(6), () => Amd(84, 2500));
        Playing(Minutes(4), () => Amd(97, 2050));
        Close();

        var row = Row(PlayChecks.GpuThrottling);

        Assert.Equal((CheckState.Found, "AMD Radeon RX 7800 XT throttled from heat in cs2"), (row.State, row.Title));
    }

    [Fact]
    public void On_AMD_a_hot_card_that_keeps_its_clock_is_not_throttling()
    {
        Start(Minutes(10));
        Playing(Minutes(10), () => Amd(97, 2500));
        Close();

        Assert.Equal(CheckState.Ok, Row(PlayChecks.GpuThrottling).State);
    }

    [Fact]
    public void Firmware_limiting_the_processor_while_the_game_ran_is_a_finding()
    {
        // One logged before the game started doesn't count.
        _eventLog.Logged.Add(_clock.GetUtcNow().AddMinutes(-5));
        Start(Minutes(10));
        Playing(Minutes(10), () => Cpu(4800, 40));
        var playing = _clock.GetUtcNow();
        Close();
        var before = Row(PlayChecks.CpuThrottling);

        _eventLog.Logged.Add(playing.AddMinutes(5));
        Start(Minutes(10));
        Playing(Minutes(10));
        Close();
        var row = Row(PlayChecks.CpuThrottling);

        Assert.Equal((CheckState.Ok, "No processor throttling in your last game"), (before.State, before.Title));
        Assert.Equal((CheckState.Found, $"Firmware held the processor back in {Name}"), (row.State, row.Title));
    }

    [Theory]
    [InlineData(40, CheckState.Found)]
    [InlineData(5, CheckState.Ok)] // Idle in a menu: a low clock is normal.
    public void A_large_lasting_clock_drop_under_load_is_processor_throttling(double loadWhileSlow, CheckState expected)
    {
        Start(Minutes(10));
        Playing(Minutes(6), () => Cpu(4800, 40));
        Playing(Minutes(4), () => Cpu(3000, loadWhileSlow));
        Close();

        var row = Row(PlayChecks.CpuThrottling);

        Assert.Equal(expected, row.State);
        if (expected == CheckState.Found)
            Assert.Equal("While busy it ran at about 3,000 MHz instead of its usual 4,800 MHz for 40% of the time.", row.Line);
    }

    [Fact]
    public void A_session_with_an_in_game_finding_is_marked_and_one_without_is_not()
    {
        Start(Minutes(5));
        Playing(Minutes(5));
        Close();
        Start(Minutes(5));
        Playing(Minutes(5), () => Busy(90, 1300, reasons: NvmlClocksEvent.HwThermalSlowdown));
        Close();

        var sessions = Engine.GetGameReport(Cs2).Sessions;

        Assert.Equal([[$"{Rtx} throttled from heat in {Name}"], []], sessions.Select(s => s.Marks));
    }

    [Fact]
    public void Each_measured_minute_keeps_the_temperatures_and_clocks_sampled_in_it()
    {
        // The first 2 minutes are left out of the session; then three measured minutes, the card hotter from the second.
        Start(Minutes(5) + TimeSpan.FromSeconds(1));
        Playing(Minutes(3), () => GpuSensors(62, 1950));
        Playing(Minutes(2) + TimeSpan.FromSeconds(1), () => GpuSensors(81, 1800));
        Close();

        var detail = Engine.GetGameReport(Cs2).LastMeasured!;

        Assert.Equal([[62d, 1950d], [81d, 1800d], [81d, 1800d]], detail.Minutes.Select(m => m.Sensors.Select(s => s.Value)));
        Assert.Equal(
            [($"{Rtx} temperature", 81d, 62d, 81d), ($"{Rtx} clock", 1800d, 1800d, 1950d)],
            detail.Sensors.Select(s => (s.Name, s.Typical, s.Lowest, s.Highest)));
    }

    [Fact]
    public void A_worse_verdict_shows_the_graphics_card_running_slower_and_hotter_after_the_change()
    {
        foreach (var _ in Enumerable.Range(0, 3))
            PlayMeasured(150, gpuTemperature: 70, gpuClock: 1950);
        Assert.True(Engine.Apply(GamingTweaks.MultiplaneOverlayOff.Id).Succeeded);
        foreach (var _ in Enumerable.Range(0, 3))
            PlayMeasured(130, gpuTemperature: 83, gpuClock: 1700);

        var newest = Engine.GetGameReport(Cs2).Newest!;

        Assert.Equal(Verdict.Worse, newest.Verdict);
        Assert.Equal(
            $"{Rtx}'s clock fell from 1,950 to 1,700 MHz after the change, and its temperature rose from 70 to 83 °C: the PC " +
            "was likely throttling, so the change may not be what made the game slower.",
            newest.Throttling);
    }

    /// <summary>A whole session of 8 measured minutes at an average FPS, the card's sensors steady.</summary>
    private void PlayMeasured(double fps, double gpuTemperature, double gpuClock)
    {
        var frames = FakeFrameCapture.Session(fps, fps * 0.7, Minutes(8)).ToList();
        _capture.Next(frames);
        GpuSensors(gpuTemperature, gpuClock);
        _events.Start(Game, Cs2, User);
        _clock.Advance(TimeSpan.FromMilliseconds(frames.Sum(f => f.FrameTimeMs)));
        Close();
        _clock.Advance(TimeSpan.FromHours(4));
    }
}
