using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Profiles;

/// <summary>
/// Lowering the background apps running beside a game, run and journaled like a tweak under its own id
/// (<c>profile.lower-priority|C:\path\game.exe</c>), so undo puts each app's priority back, even after a crash. The apps
/// are picked when the game starts; each is one step, so the journal keeps each app's own priority.
/// </summary>
public static class LowerPriority
{
    public const string IdPrefix = "profile.lower-priority|";

    public static string TweakIdFor(string gameExe) => IdPrefix + gameExe;

    /// <param name="apps">The apps to lower, by process; none when the tweak is only named (the Undo history).</param>
    public static TweakDefinition Define(string gameExe, IEnumerable<(int ProcessId, string ExePath)> apps) => new(
        TweakIdFor(gameExe),
        Sections.Gaming,
        $"Lower background apps' priority while {Path.GetFileNameWithoutExtension(WinPath.FileName(gameExe))} runs",
        "Sets the apps running beside the game to Below normal priority when it starts, so the game gets the processor first.",
        "Chosen by you in a per-game profile.",
        [],
        EvidenceTier.Situational,
        "Puts each app back to the priority it had, unless it has closed since.",
        [.. apps.Select(app => new LowerPriorityStep(app.ProcessId, app.ExePath))])
    {
        ProfileEligible = true,
    };
}

/// <summary>
/// Sets one running app to Below normal priority. "On" means it isn't back at Normal: it is lower, the app chose
/// another priority itself, or it has closed.
/// </summary>
public sealed record LowerPriorityStep(int ProcessId, string ExePath) : TweakStep
{
    public override ChangeTarget Target => new ProcessTarget(ExePath);

    public override string DescribeChange() => $"Set {ExePath} (process {ProcessId}) to Below normal priority";

    public override bool IsApplied(SystemAdapters system) =>
        system.Processes.PriorityOf(ProcessId, ExePath) is not ProcessPriority.Normal;

    public override StepRecord Capture(SystemAdapters system) =>
        new LoweredPriorityRecord(ProcessId, ExePath, system.Processes.PriorityOf(ProcessId, ExePath) ?? ProcessPriority.Normal);

    /// <summary>An app that closed since the game started has nothing left to lower.</summary>
    public override void Apply(SystemAdapters system)
    {
        if (system.Processes.PriorityOf(ProcessId, ExePath) is not null)
            system.Processes.SetPriority(ProcessId, ProcessPriority.BelowNormal);
    }
}

/// <summary>
/// An app a profile lowered, and the priority it had. Undo puts that back while the same process still runs at Below
/// normal; once it has closed (its id may belong to another program by then) there is nothing to put back.
/// </summary>
public sealed record LoweredPriorityRecord(int ProcessId, string ExePath, ProcessPriority Was) : StepRecord
{
    /// <summary>The app runs in one account's session.</summary>
    public override bool AffectsEveryAccount() => false;

    /// <summary>A priority something else set since is left as it is, quietly: the app or the user chose it.</summary>
    public override string? FindConflict(SystemAdapters system) => null;

    public override void Undo(SystemAdapters system)
    {
        if (system.Processes.PriorityOf(ProcessId, ExePath) == ProcessPriority.BelowNormal)
            system.Processes.SetPriority(ProcessId, Was);
    }
}
