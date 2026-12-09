using Elynt.Core.Checks;
using Elynt.Core.Journal;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests.Checks;

/// <summary>
/// The mouse polling test's result, which the window measures from Raw Input and the Engine only keeps, for the whole
/// PC like the other tests' results, so PC checks shows it and Home stops listing the test as not run.
/// </summary>
public sealed class MousePollingStoreTests
{
    private readonly InMemoryTestResultStore _results = new();

    private Engine NewEngine(string user = "S-1-5-21-test") => new(
        Catalogue.Default,
        new SystemAdapters(new FakeRegistry(), new FakeSystemInfo()),
        new ChangeJournal(new InMemoryJournalStore()),
        user,
        testResults: _results);

    [Fact]
    public void The_windows_measurement_is_kept_for_every_account_on_the_PC()
    {
        var measured = new MousePollingResult(new DateTimeOffset(2026, 12, 9, 19, 0, 0, TimeSpan.Zero),
            [new MouseRate("Logitech G502 HERO Gaming Mouse", 1000, 1987), new MouseRate("Logitech USB Receiver", null, 3)]);
        Assert.Null(NewEngine().ListChecks(new FakeDisplays().Readings()).Tests.MousePolling);

        var kept = NewEngine().SaveMousePolling(measured);

        var tests = NewEngine("S-1-5-21-another").ListChecks(new FakeDisplays().Readings()).Tests;
        Assert.Equal(measured.RanAt, kept.RanAt);
        Assert.Equal(
            [("Logitech G502 HERO Gaming Mouse", 1000.0, 1987), ("Logitech USB Receiver", (double?)null, 3)],
            tests.MousePolling?.Mice.Select(m => (m.Name, m.Hz, m.Reports)));
        Assert.Null(tests.DriverLatency);
    }
}
