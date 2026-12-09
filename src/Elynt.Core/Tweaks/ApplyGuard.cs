namespace Elynt.Core.Tweaks;

/// <summary>
/// A transient, on-the-PC reason a tweak can't be applied right now, with a plain-language guide for clearing it.
/// Unlike <see cref="Applicability"/> (a fixed mismatch with this PC's hardware, edition or build), a guard reflects
/// a state the user can change by hand and then try again (e.g. Microsoft Defender's Tamper Protection being on).
/// The Engine refuses to apply while it is set, and the UI shows the guide and greys the switch.
/// </summary>
public interface IApplyGuard
{
    /// <summary>Why the tweak can't be applied now, with the steps that clear it, or null when it may go ahead.</summary>
    ApplyBlock? Blocking(SystemAdapters system);
}

/// <summary>
/// Why a tweak can't be turned on for now, and how the user clears it by hand: the window shows the steps as a numbered
/// list, and a refusal says the same in one paragraph (<see cref="Text"/>).
/// </summary>
/// <param name="Reason">Why, ending with what the steps are for ("To turn it off:").</param>
/// <param name="Steps">What to do, in order.</param>
/// <param name="After">What to do once the steps are done.</param>
public sealed record ApplyBlock(string Reason, IReadOnlyList<GuideStep> Steps, string After)
{
    /// <summary>The whole guide as one paragraph, its steps numbered inline ("1) … 2) …").</summary>
    public string Text => string.Join(" ", [Reason, .. Steps.Select((step, i) => $"{i + 1}) {step.Sentence}"), After]);
}

/// <summary>One step of an <see cref="ApplyBlock"/>'s guide.</summary>
public sealed record GuideStep(string Text)
{
    /// <summary>A repair tool for a problem this step can run into, which the window links to under the step.</summary>
    public RepairLink? Fix { get; init; }

    /// <summary>The step with its fix, as one paragraph words it.</summary>
    internal string Sentence => Fix is { } fix ? $"{Text} {fix.When} with \"{fix.ToolName}\" in this app's Repair section." : Text;
}

/// <summary>A link from a guide step to one of the Repair page's tools.</summary>
/// <param name="When">When the tool is needed, as the start of a sentence ("If it opens as a blank white window, fix that first").</param>
/// <param name="ToolId">The repair tool the link opens the Repair page on.</param>
/// <param name="ToolName">The tool's name as the Repair page shows it, which is the link's text.</param>
public sealed record RepairLink(string When, string ToolId, string ToolName);
