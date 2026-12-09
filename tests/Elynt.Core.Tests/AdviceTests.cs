using Elynt.Core.Journal;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests;

/// <summary>
/// Advice the app can't apply itself, such as Xbox mode (spec #103 user story 54), listed by the Engine only on PCs it
/// fits.
/// </summary>
public class AdviceTests
{
    private readonly FakeSystemInfo _system = new();

    private IReadOnlyList<AdviceView> ListAdvice() =>
        new Engine(Catalogue.Default, new SystemAdapters(new FakeRegistry(), _system), new ChangeJournal(new InMemoryJournalStore()), "S-1-5-21-test")
            .ListAdvice();

    [Theory]
    [InlineData(HardwareTraits.Handheld | HardwareTraits.Laptop)]
    [InlineData(HardwareTraits.LowMemory)]
    public void Xbox_mode_is_advised_on_the_Gaming_page_of_handhelds_and_PCs_with_little_memory(HardwareTraits traits)
    {
        _system.Hardware |= traits;

        var advice = Assert.Single(ListAdvice(), a => a.Id == GamingTweaks.XboxModeAdvice.Id);

        Assert.Equal(Sections.Gaming, advice.Section);
        Assert.Contains("Xbox mode", advice.Title);
        Assert.Contains("can't switch", advice.Text);
        Assert.NotEmpty(advice.Sources);
    }

    [Fact]
    public void A_desktop_with_plenty_of_memory_gets_no_Xbox_mode_advice()
    {
        _system.Hardware = HardwareTraits.NvidiaGpu | HardwareTraits.AmdCpu;

        Assert.DoesNotContain(ListAdvice(), a => a.Id == GamingTweaks.XboxModeAdvice.Id);
    }
}
