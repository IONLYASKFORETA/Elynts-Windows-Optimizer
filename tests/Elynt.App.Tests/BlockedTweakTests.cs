using Elynt.App.ViewModels;
using Elynt.Core;
using Elynt.Core.Journal;
using Elynt.Core.Repair;
using Elynt.Core.Tests;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>
/// A tweak blocked until the user clears something by hand (Defender's Tamper Protection), as the detail pane shows it:
/// why, the steps as a numbered list, and a link from a step to the repair tool that helps with it.
/// </summary>
public class BlockedTweakTests
{
    private readonly FakeDefenderState _defender = new() { TamperProtectionOn = true };

    private TweakItemViewModel DefenderOff()
    {
        var engine = new Engine(
            Catalogue.Default,
            new SystemAdapters(new FakeRegistry(), new FakeSystemInfo()) { DefenderState = _defender },
            new ChangeJournal(new InMemoryJournalStore()),
            "S-1-5-21-test");
        var view = engine.ListTweaks().Single(t => t.Id == SecurityTweaks.DefenderOff.Id);
        return new TweakItemViewModel(view, (_, _) => Task.CompletedTask);
    }

    [Fact]
    public void The_Defender_steps_are_a_numbered_list_after_why_and_before_what_to_do_next()
    {
        var row = DefenderOff();

        Assert.StartsWith("Turn off Tamper Protection first", row.BlockIntro);
        Assert.Equal(
            [
                ("1.", "Open Windows Security: press Start, type \"Windows Security\" and open it."),
                ("2.", "Go to Virus & threat protection."),
                ("3.", "Under \"Virus & threat protection settings\", click Manage settings."),
                ("4.", "Switch Tamper Protection off, and accept the Windows prompt."),
            ],
            row.BlockSteps.Select(s => (s.Number, s.Text)));
        Assert.StartsWith("Then come back here", row.BlockAfter);
    }

    [Fact]
    public void Repair_the_Windows_Security_app_is_a_link_that_opens_Repair_with_that_tool_selected()
    {
        var step = DefenderOff().BlockSteps[0];

        Assert.True(step.HasFix);
        Assert.Equal("If it opens as a blank white window, fix that first:", step.FixWhen);
        Assert.Equal("Repair the Windows Security app", step.FixName);
        Assert.Equal(new PageTarget(Sections.Repair, RepairToolIds.WindowsSecurityApp), step.Opens);
    }

    [Fact]
    public void A_block_with_no_steps_shows_its_reason_alone()
    {
        var row = new TweakItemViewModel(
            new TweakView("test.blocked", Sections.Security, "Blocked", "", "", [], EvidenceTier.Proven, [], "", SessionRefresh.None,
                TweakState.Off, CanUndo: false) { BlockedReason = "Close the game first." },
            (_, _) => Task.CompletedTask);

        Assert.Equal("Close the game first.", row.BlockIntro);
        Assert.Empty(row.BlockSteps);
        Assert.Null(row.BlockAfter);
    }
}
