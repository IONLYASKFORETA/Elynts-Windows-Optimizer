using Elynt.Core;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>
/// The in-app confirmation: buttons named for what they do ("Remove apps" and "Cancel", never Yes and No), the safe
/// choice as the default that closing the dialog also answers, what can't be undone in red, and a title the message
/// doesn't repeat.
/// </summary>
public class ConfirmationTests
{
    [Fact]
    public void A_destructive_question_draws_its_go_ahead_in_red_and_makes_cancel_the_safe_choice()
    {
        var confirmation = new Confirmation(new Question("Delete Steam from startup?", "It can't be undone.", "Delete it", ConfirmRisk.Destructive));

        Assert.Equal(
            [
                new ConfirmChoice("Delete it", ChoiceLook.Destructive, IsSafe: false),
                new ConfirmChoice("Cancel", ChoiceLook.Plain, IsSafe: true),
            ],
            confirmation.Choices);
    }

    [Fact]
    public void Starting_an_on_off_test_first_says_the_change_will_be_off_in_some_sessions()
    {
        var question = Question.OnOffTest("Use the Ultimate Performance power plan", "Fortnite");

        Assert.Equal(("Run an on-off test in Fortnite?", "Start the test", ConfirmRisk.Ordinary), (question.Title, question.GoAhead, question.Risk));
        Assert.Contains("off in some of your Fortnite sessions", question.Message);
        Assert.Contains("Stop", question.Message);
    }

    [Fact]
    public void An_ordinary_question_draws_its_go_ahead_as_the_primary_button()
    {
        var confirmation = new Confirmation(new Question("Turn on PawnIO?", "It installs a driver.", "Install PawnIO"));

        Assert.Equal(new ConfirmChoice("Install PawnIO", ChoiceLook.Primary, IsSafe: false), confirmation.Choices[0]);
    }

    [Fact]
    public void The_safe_choice_can_say_what_it_does_instead_of_cancel()
    {
        var confirmation = new Confirmation(new Question("Restart now?", "Save your work first.", "Restart now", Safe: "Later"));

        Assert.Equal(
            [
                new ConfirmChoice("Restart now", ChoiceLook.Primary, IsSafe: false),
                new ConfirmChoice("Later", ChoiceLook.Plain, IsSafe: true),
            ],
            confirmation.Choices);
    }

    [Fact]
    public void Closing_the_dialog_without_pressing_a_button_does_not_go_ahead()
    {
        var confirmation = new Confirmation(new Question("Remove apps?", "It can't be undone.", "Remove apps", ConfirmRisk.Destructive));

        Assert.False(confirmation.GoesAhead);
    }

    [Fact]
    public void Pressing_the_go_ahead_button_goes_ahead_and_the_safe_one_does_not()
    {
        var confirmation = new Confirmation(new Question("Remove apps?", "It can't be undone.", "Remove apps", ConfirmRisk.Destructive));

        confirmation.Press(confirmation.Choices[0]);
        Assert.True(confirmation.GoesAhead);
        confirmation.Press(confirmation.Choices[1]);
        Assert.False(confirmation.GoesAhead);
    }

    [Fact]
    public void A_note_has_a_single_OK_that_is_also_the_safe_choice()
    {
        var note = Confirmation.Note();

        Assert.Equal([new ConfirmChoice("OK", ChoiceLook.Primary, IsSafe: true)], note.Choices);
        Assert.False(note.GoesAhead);
    }

    [Fact]
    public void A_destructive_tweak_asks_with_its_name_says_what_cant_be_undone_once_and_names_its_button()
    {
        var question = Question.Destructive(Tweak("Stop these apps being installed for new accounts") with
        {
            Reversibility = Reversibility.Destructive,
            DestructiveWarning = "Windows keeps no copy to put these apps back for new accounts.",
            ConfirmButton = "Remove apps",
        });

        Assert.Equal(
            new Question(
                "Stop these apps being installed for new accounts?",
                "This can't be undone. Windows keeps no copy to put these apps back for new accounts.",
                "Remove apps",
                ConfirmRisk.Destructive),
            question);
    }

    [Fact]
    public void A_tweak_with_a_warning_to_read_asks_with_its_name_and_shows_the_warning_alone()
    {
        var question = Question.Warning(Tweak("Uninstall OneDrive") with
        {
            ApplyWarning = "Files that are only in the cloud are not on this PC.",
            ConfirmButton = "Uninstall OneDrive",
        });

        Assert.Equal(
            new Question("Uninstall OneDrive?", "Files that are only in the cloud are not on this PC.", "Uninstall OneDrive"),
            question);
    }

    [Fact]
    public void A_tweak_that_names_no_button_is_confirmed_with_turn_it_on()
    {
        var question = Question.Warning(Tweak("Some tweak") with { ApplyWarning = "Read this first." });

        Assert.Equal("Turn it on", question.GoAhead);
    }

    private static TweakView Tweak(string name) => new(
        "test.tweak", Sections.DebloatAndPrivacy, name, "", "", [], EvidenceTier.Proven, [], "", SessionRefresh.None,
        TweakState.Off, CanUndo: false);
}
