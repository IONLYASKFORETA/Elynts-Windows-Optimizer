using Elynt.Core;

namespace Elynt.App;

/// <summary>What going ahead does: something ordinary, or something that can't be undone or is risky.</summary>
public enum ConfirmRisk
{
    Ordinary,
    Destructive,
}

/// <summary>How a button is drawn: the theme's plain, primary (the accent wave) or destructive (red) button.</summary>
public enum ChoiceLook
{
    Plain,
    Primary,
    Destructive,
}

/// <summary>
/// A question for the in-app dialog, worded as Windows asks of a dialog: the title asks it, the message says only what
/// the user needs to know to answer (never the title again), and each button says what it does.
/// </summary>
/// <param name="GoAhead">The button that goes ahead, named for what it does ("Remove apps").</param>
/// <param name="Safe">The button that doesn't: "Cancel", or what not going ahead does instead ("Later").</param>
public sealed record Question(string Title, string Message, string GoAhead, ConfirmRisk Risk = ConfirmRisk.Ordinary, string Safe = "Cancel")
{
    /// <summary>The go-ahead word for a tweak that asks first but names none.</summary>
    private const string TurnItOn = "Turn it on";

    /// <summary>The separate confirmation a destructive tweak needs before it is applied.</summary>
    public static Question Destructive(TweakView tweak) =>
        new($"{tweak.Name}?", $"This can't be undone. {tweak.DestructiveWarning}", tweak.ConfirmButton ?? TurnItOn, ConfirmRisk.Destructive);

    /// <summary>The warning a tweak needs read before it is applied (OneDrive, the Store, Defender).</summary>
    public static Question Warning(TweakView tweak) =>
        new($"{tweak.Name}?", tweak.ApplyWarning ?? "", tweak.ConfirmButton ?? TurnItOn);
}

/// <summary>
/// One button of a confirmation: its text and how it is drawn. The safe choice is the default button, has the keyboard
/// focus, and is the answer when the dialog is closed or Escape is pressed.
/// </summary>
public sealed record ConfirmChoice(string Text, ChoiceLook Look, bool IsSafe);

/// <summary>
/// The buttons of one question put to the user in the in-app dialog, go-ahead first, and whether the user went ahead.
/// Needs no WPF, so it is tested on its own; <see cref="ConfirmDialog"/> draws it.
/// </summary>
public sealed class Confirmation
{
    public Confirmation(Question question)
        : this(
        [
            new(question.GoAhead, question.Risk == ConfirmRisk.Destructive ? ChoiceLook.Destructive : ChoiceLook.Primary, IsSafe: false),
            new(question.Safe, ChoiceLook.Plain, IsSafe: true),
        ])
    {
    }

    private Confirmation(IReadOnlyList<ConfirmChoice> choices) => Choices = choices;

    /// <summary>A note with a single OK, which closing it also answers.</summary>
    public static Confirmation Note() => new([new ConfirmChoice("OK", ChoiceLook.Primary, IsSafe: true)]);

    public IReadOnlyList<ConfirmChoice> Choices { get; }

    /// <summary>
    /// The go-ahead button was pressed. False until it is, so closing the dialog any other way answers the safe choice.
    /// </summary>
    public bool GoesAhead { get; private set; }

    public void Press(ConfirmChoice choice) => GoesAhead = !choice.IsSafe;
}
