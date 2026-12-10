using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Startup;
using Elynt.Core.Tests.Startup;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Time.Testing;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// This PC: boot time from Windows' log of each start and background load read after each sign-in, compared before
/// and after the changes made between them, through the Engine's commands over a scripted boot log, scripted
/// performance readings and the fake clock. The random source is seeded, so every range is the same on every run.
/// </summary>
public sealed class ThisPcTests
{
    private const string User = "S-1-5-21-test";

    private static readonly TweakDefinition EdgeBackground = DebloatTweaks.EdgeBackgroundOff;

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 2, 8, 0, 0, TimeSpan.Zero));
    private readonly FakeBootEvents _boots = new();
    private readonly FakeBackgroundLoad _load;
    // The game measured now, PC-wide, as the service shares it between the session recorder and every account's Engine.
    private readonly LiveFeed _live = new();
    private readonly FakeSystemInfo _windows = new() { OsBuild = "26100.4652" };
    private readonly FakeRegistry _registry = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeStartupSources _startup = new();
    // Whole-PC readings, shared by every account's Engine as the service shares its file.
    private readonly InMemoryThisPcStore _thisPc = new();

    public ThisPcTests() => _load = new FakeBackgroundLoad(_clock);

    private Engine NewEngine(string user = User) => new(
        Catalogue.Default,
        new SystemAdapters(_registry, _windows)
        {
            BootEvents = _boots,
            BackgroundLoad = _load,
            Startup = new StartupAdapters(_startup, new FakeScheduledTasks(), new FakeFileSignatures(), new FakeStartupImpactLog()),
        },
        _journal,
        user,
        clock: _clock,
        random: new Random(1),
        live: _live,
        thisPc: _thisPc);

    /// <summary>Moves the clock on in 5-second steps, as the service's timers would see it pass.</summary>
    private void Pass(TimeSpan time)
    {
        for (var passed = TimeSpan.Zero; passed < time; passed += TimeSpan.FromSeconds(5))
            _clock.Advance(TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// A sign-in a day after the last, whose background load reads steadily as given, and its reading, which the service
    /// asks for as the user signs in.
    /// </summary>
    private async Task<SignInReading?> SignInAsync(CancellationToken cancellation, int programs, double memoryInUseGb, double cpuPercent)
    {
        _clock.Advance(TimeSpan.FromDays(1));
        _load.Steady(programs, memoryInUseGb, cpuPercent);
        var reading = NewEngine().RecordBackgroundLoadAsync(_clock.GetUtcNow(), cancellation);
        Pass(TimeSpan.FromMinutes(7));
        return await reading.WaitAsync(cancellation);
    }

    /// <summary>A real restart a day after the last, taking each of <paramref name="seconds"/> in turn.</summary>
    private void Restarts(params double[] seconds)
    {
        foreach (var boot in seconds)
        {
            _clock.Advance(TimeSpan.FromDays(1));
            _boots.Restart(_clock.GetUtcNow(), boot);
            _clock.Advance(TimeSpan.FromMinutes(10));
        }
    }

    private void Apply(TweakDefinition tweak) => Assert.True(NewEngine().Apply(tweak.Id).Succeeded);

    [Fact]
    public void Boot_time_is_better_when_the_middle_real_restart_after_a_change_is_well_under_the_middle_one_before()
    {
        Restarts(41, 40, 42, 39, 41, 40);
        Apply(EdgeBackground);
        Restarts(33, 34, 32, 33, 35, 33);

        var boot = Assert.Single(NewEngine().GetThisPcReport().BootTime.Comparisons);
        Assert.Equal(Verdict.Better, boot.Verdict);
        Assert.Equal("Boot time down", boot.Reason);
        Assert.Equal([new ComparedChange(EdgeBackground.Id, EdgeBackground.Name)], boot.Changes);
        Assert.Equal((6, 6), (boot.Before, boot.After));
        var range = Assert.Single(boot.Ranges);
        Assert.Equal((PcMeasure.BootTime, 40.5, 33.0), (range.Measure, range.Range.Before, range.Range.After));
    }

    [Fact]
    public void Starts_from_Fast_Startup_and_restarts_that_finish_an_update_are_left_out_and_counted()
    {
        Restarts(41, 40, 42, 39, 41);
        _boots.FastStartup(_clock.GetUtcNow().AddHours(1), 9);
        Apply(EdgeBackground);
        Restarts(40, 41, 39, 42);
        // Quick starts and one slow update restart after the change, which would fake a result if they counted.
        _boots.FastStartup(_clock.GetUtcNow().AddHours(1), 8).FastStartup(_clock.GetUtcNow().AddHours(2), 10)
            .AfterUpdate(_clock.GetUtcNow().AddHours(3), 95);

        var report = NewEngine().GetThisPcReport();

        Assert.Equal((9, 3, 1), (report.BootTime.Readings, report.FastStartups, report.UpdateRestarts));
        var boot = Assert.Single(report.BootTime.Comparisons);
        Assert.Equal((5, 4), (boot.Before, boot.After));
        Assert.Equal((Verdict.NotEnoughPlay, "About 1 more restart after the change", 1), (boot.Verdict, boot.Reason, boot.More));
    }

    [Fact]
    public void Too_few_restarts_before_a_change_cant_be_made_up_so_it_says_a_verdict_needs_5_on_each_side()
    {
        Restarts(41, 40, 42, 39);
        Apply(EdgeBackground);
        Restarts(33, 34, 32, 33, 35, 33);

        var boot = Assert.Single(NewEngine().GetThisPcReport().BootTime.Comparisons);
        Assert.Equal(Verdict.NotEnoughPlay, boot.Verdict);
        Assert.Equal("Too few restarts before the change to compare: a verdict needs 5 on each side", boot.Reason);
        Assert.Null(boot.More);
        Assert.Empty(boot.Ranges);
    }

    [Fact]
    public void Boot_time_is_worse_when_the_middle_restart_after_the_changes_is_well_over_the_one_before()
    {
        Restarts(33, 34, 32, 33, 35);
        Apply(EdgeBackground);
        Apply(DebloatTweaks.WidgetsOff);
        Restarts(41, 40, 42, 39, 41);

        var boot = Assert.Single(NewEngine().GetThisPcReport().BootTime.Comparisons);
        Assert.Equal((Verdict.Worse, "Boot time up"), (boot.Verdict, boot.Reason));
        Assert.Equal([EdgeBackground.Name, DebloatTweaks.WidgetsOff.Name], boot.Changes.Select(c => c.Name));
    }

    [Fact]
    public void No_clear_difference_when_the_whole_range_stays_inside_the_normal_spread_of_10_percent()
    {
        Restarts(40, 41, 40, 39, 40, 41);
        Apply(EdgeBackground);
        Restarts(40, 40, 41, 39, 40, 40);

        var boot = Assert.Single(NewEngine().GetThisPcReport().BootTime.Comparisons);
        Assert.Equal((Verdict.NoClearDifference, "No change bigger than the normal spread from one restart to the next"), (boot.Verdict, boot.Reason));
        var range = Assert.Single(boot.Ranges).Range;
        Assert.False(boot.SpreadMeasured);
        Assert.Equal(4.0, range.NoiseFloor!.Value, 6);
    }

    [Fact]
    public void Undoing_a_change_between_restarts_is_compared_too_and_named_as_undone()
    {
        Apply(EdgeBackground);
        Restarts(33, 34, 32, 33, 35);
        Assert.True(NewEngine().UndoTweak(EdgeBackground.Id).Succeeded);
        Restarts(41, 40, 42, 39, 41);

        var boot = Assert.Single(NewEngine().GetThisPcReport().BootTime.Comparisons);
        Assert.Equal(Verdict.Worse, boot.Verdict);
        Assert.Equal([new ComparedChange(EdgeBackground.Id, EdgeBackground.Name, Undone: true)], boot.Changes);
    }

    [Fact]
    public void A_Windows_update_starts_the_comparison_again_so_restarts_from_before_it_arent_compared_with_those_after()
    {
        Restarts(41, 40, 42, 39, 41);
        Assert.Empty(NewEngine().GetThisPcReport().BootTime.Comparisons);
        _windows.OsBuild = "26100.4946";
        Apply(EdgeBackground);
        Restarts(33, 34, 32, 33, 35);

        var part = NewEngine().GetThisPcReport().BootTime;
        Assert.Empty(part.Comparisons);
        Assert.Equal("Windows update to 26100.4946", part.StartedAgain?.What);
        Assert.Null(part.Newest);
    }

    [Fact]
    public void Restarts_already_kept_stay_after_Windows_log_rolls_over()
    {
        Restarts(41, 40, 42, 39, 41);
        NewEngine().GetThisPcReport();
        _boots.Forget(oldest: 5);
        Apply(EdgeBackground);
        Restarts(33, 34, 32, 33, 35);

        var report = NewEngine().GetThisPcReport();
        Assert.Equal(10, report.BootTime.Readings);
        Assert.Equal(Verdict.Better, Assert.Single(report.BootTime.Comparisons).Verdict);
    }

    [Fact]
    public void A_log_that_cant_be_read_says_why_and_the_restarts_kept_so_far_still_count()
    {
        Restarts(41, 40, 42);
        NewEngine().GetThisPcReport();
        _boots.Fail("The Event Log service isn't running.");

        var report = NewEngine().GetThisPcReport();
        Assert.Equal("The Event Log service isn't running.", report.BootLogUnread);
        Assert.Equal(3, report.BootTime.Readings);
        Assert.Equal([new PcValue(PcMeasure.BootTime, 42)], report.BootTime.Last);
    }

    [Fact(Timeout = 10_000)]
    public async Task Background_load_is_the_middle_of_2_minutes_of_readings_taken_5_minutes_after_sign_in()
    {
        var signedIn = _clock.GetUtcNow();
        _load.Then(new(212, 6.4, 9.0), new(209, 6.2, 1.0), new(211, 6.1, 2.5), new(230, 6.3, 1.0)).Steady(205, 6.0, 1.5);
        var reading = NewEngine().RecordBackgroundLoadAsync(signedIn, TestContext.Current.CancellationToken);

        Pass(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(5));
        Assert.Empty(_load.ReadAt);
        Pass(TimeSpan.FromMinutes(3));
        var kept = await reading.WaitAsync(TestContext.Current.CancellationToken);

        // A first read at 5 minutes starts the CPU's count, which Windows measures between two reads, and isn't kept
        // (its 9% CPU is left out); then a read every 5 seconds up to 7 minutes.
        Assert.Equal(25, _load.ReadAt.Count);
        Assert.Equal((signedIn.AddMinutes(5), signedIn.AddMinutes(7)), (_load.ReadAt[0], _load.ReadAt[^1]));
        Assert.Equal(new SignInReading(signedIn, 205, 6.0, 1.5, "26100.4652", null), kept);
        var part = NewEngine().GetThisPcReport().BackgroundLoad;
        Assert.Equal((1, signedIn), (part.Readings, part.LastAt));
        Assert.Equal([new(PcMeasure.Programs, 205), new(PcMeasure.MemoryInUse, 6.0), new(PcMeasure.IdleCpu, 1.5)], part.Last);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_sign_in_the_service_learns_of_more_than_5_minutes_late_is_left_out()
    {
        var signedIn = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromMinutes(6));

        var kept = await NewEngine().RecordBackgroundLoadAsync(signedIn, TestContext.Current.CancellationToken);

        Assert.Null(kept);
        Assert.Empty(_load.ReadAt);
        Assert.Equal(0, NewEngine().GetThisPcReport().BackgroundLoad.Readings);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_game_played_during_the_reading_leaves_that_sign_in_out()
    {
        var reading = NewEngine().RecordBackgroundLoadAsync(_clock.GetUtcNow(), TestContext.Current.CancellationToken);
        Pass(TimeSpan.FromMinutes(6));
        using (_live.Begin(User, new MeasuredGame(@"C:\Games\Fortnite\FortniteClient-Win64-Shipping.exe", "Fortnite")))
            Pass(TimeSpan.FromMinutes(1));

        Assert.Null(await reading.WaitAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, NewEngine().GetThisPcReport().BackgroundLoad.Readings);
    }

    [Fact(Timeout = 10_000)]
    public async Task Readings_that_fail_leave_that_sign_in_out()
    {
        _load.Fail("The performance counters are switched off in the registry.");
        var reading = NewEngine().RecordBackgroundLoadAsync(_clock.GetUtcNow(), TestContext.Current.CancellationToken);
        Pass(TimeSpan.FromMinutes(7));

        Assert.Null(await reading.WaitAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, NewEngine().GetThisPcReport().BackgroundLoad.Readings);
    }

    [Fact(Timeout = 10_000)]
    public async Task Background_load_is_better_when_programs_running_and_memory_in_use_fall_after_a_change()
    {
        var cancellation = TestContext.Current.CancellationToken;
        foreach (var (programs, memory, cpu) in new[] { (212, 6.1, 2.1), (215, 6.2, 1.9), (210, 6.0, 2.2), (213, 6.1, 2.0), (211, 6.2, 2.1) })
            await SignInAsync(cancellation, programs, memory, cpu);
        Apply(EdgeBackground);
        foreach (var (programs, memory, cpu) in new[] { (174, 4.9, 2.0), (176, 5.0, 2.1), (173, 4.8, 1.9), (175, 4.9, 2.2), (174, 5.0, 2.0) })
            await SignInAsync(cancellation, programs, memory, cpu);

        var load = Assert.Single(NewEngine().GetThisPcReport().BackgroundLoad.Comparisons);
        Assert.Equal(Verdict.Better, load.Verdict);
        Assert.Equal("Programs running down, memory in use down, idle CPU about the same", load.Reason);
        Assert.Equal([EdgeBackground.Name], load.Changes.Select(c => c.Name));
        Assert.Equal((5, 5), (load.Before, load.After));
        Assert.Equal(
            [(PcMeasure.Programs, 212.0, 174.0), (PcMeasure.MemoryInUse, 6.1, 4.9), (PcMeasure.IdleCpu, 2.1, 2.0)],
            load.Ranges.Select(r => (r.Measure, r.Range.Before, r.Range.After)));
    }

    [Fact]
    public void A_startup_app_turned_off_between_restarts_is_the_change_its_boot_time_is_compared_for()
    {
        const string discord = @"C:\Users\aden\AppData\Local\Discord\Update.exe";
        _startup.Run.Add(new RunValue(RunKey.CurrentUser, "Discord", $"\"{discord}\" --processStart Discord.exe", discord));
        Restarts(41, 40, 42, 39, 41);
        Assert.True(NewEngine().SetStartupItemEnabled("run:HKCU:Discord", enabled: false).Succeeded);
        Restarts(33, 34, 32, 33, 35);

        var boot = Assert.Single(NewEngine().GetThisPcReport().BootTime.Comparisons);
        Assert.Equal(Verdict.Better, boot.Verdict);
        Assert.Equal(["Startup item: Discord"], boot.Changes.Select(c => c.Name));
    }

    [Fact]
    public void With_10_restarts_before_a_change_the_normal_spread_is_measured_on_this_PC()
    {
        Restarts(40, 41, 40, 39, 40, 42, 41, 42, 43, 42);
        Apply(EdgeBackground);
        Restarts(33, 34, 32, 33, 35, 33);

        var boot = Assert.Single(NewEngine().GetThisPcReport().BootTime.Comparisons);
        Assert.True(boot.SpreadMeasured);
        // The first five restarts' middle is 40 s, the last five's 42 s: a spread of 5%.
        Assert.Equal(0.05 * 41, Assert.Single(boot.Ranges).Range.NoiseFloor!.Value, 6);
        Assert.Equal(Verdict.Better, boot.Verdict);
    }

    [Fact]
    public void Every_account_sees_the_same_restarts_with_the_changes_in_its_own_Undo_history()
    {
        Restarts(41, 40, 42, 39, 41);
        Apply(EdgeBackground);
        Restarts(33, 34, 32, 33, 35);

        var another = NewEngine("S-1-5-21-another").GetThisPcReport().BootTime;
        Assert.Equal(10, another.Readings);
        // A whole-PC change is in every administrator account's Undo history.
        Assert.Equal([EdgeBackground.Name], Assert.Single(another.Comparisons).Changes.Select(c => c.Name));
    }

    [Fact]
    public void Readings_kept_on_disk_survive_a_service_restart_and_a_damaged_file_starts_afresh()
    {
        var folder = Directory.CreateTempSubdirectory("elynt-this-pc-").FullName;
        try
        {
            var path = Path.Combine(folder, "this-pc.json");
            Engine EngineOnDisk() => new(Catalogue.Default, new SystemAdapters(_registry, _windows) { BootEvents = _boots }, _journal, User,
                clock: _clock, thisPc: new JsonFileThisPcStore(path));
            Restarts(41, 40, 42);
            EngineOnDisk().GetThisPcReport();
            _boots.Forget(oldest: 3);

            Assert.Equal(3, EngineOnDisk().GetThisPcReport().BootTime.Readings);

            File.WriteAllText(path, "{ not json");
            Assert.Equal(0, EngineOnDisk().GetThisPcReport().BootTime.Readings);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
