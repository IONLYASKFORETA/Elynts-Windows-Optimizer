using Elynt.Core.Games;
using Elynt.Core.Profiles;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Logging;

namespace Elynt.Core;

public partial interface IEngine
{
    /// <summary>
    /// The core choice a per-game profile can make on this PC, for the editor to offer: the V-Cache cores on a Ryzen 9
    /// X3D with two CCDs, the P-cores on an Intel processor with P-cores and E-cores, otherwise none (every core).
    /// </summary>
    CoreChoice ProfileCoreChoice();
}

/// <summary>
/// The newer per-game profile options. Changes to other programs while a game runs (closing background apps, lowering
/// their priority, capping one app's uploads) never touch anti-cheat, Windows itself, the game's own processes, or a
/// launcher the game needs. The game's own cores are chosen from the processor's CPU sets.
/// </summary>
public sealed partial class Engine
{
    public CoreChoice ProfileCoreChoice() => GameCores.Offered(system.System.Hardware, ReadCpuSets());

    /// <summary>The processor's CPU sets, or none (logged) when they can't be read.</summary>
    private IReadOnlyList<CpuSet> ReadCpuSets()
    {
        try
        {
            return system.CpuSets?.Read() ?? [];
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Couldn't read the processor's CPU sets");
            return [];
        }
    }

    /// <summary>Why the profile's core choice can't be saved on this PC, or null when it can.</summary>
    private string? WhyNotCoresInProfile(GameProfile profile) =>
        profile.Cores == CoreChoice.AllCores || ProfileCoreChoice() == profile.Cores ? null : DoesNotFit(profile.Cores);

    /// <summary>
    /// Why the profile's upload cap can't be saved, or null when it can. Anti-cheat and Windows' own programs are never
    /// slowed, and the game's own uploads are what it needs while it runs.
    /// </summary>
    private static string? WhyNotUploadCapInProfile(GameProfile profile)
    {
        if (profile.UploadCap is not { } cap)
            return null;
        var name = WinPath.FileName(cap.App);
        if (!PerGameTweak.IsProgramPath(cap.App))
            return $"'{cap.App}' isn't a full path to a program.";
        if (WinPath.Same(cap.App, profile.ExePath))
            return "A profile can't cap its own game's uploads: the game would lag.";
        if (HardRules.IsAntiCheat(cap.App))
            return $"'{name}' is anti-cheat, so a profile never caps its uploads.";
        if (HardRules.Violation(new ProcessTarget(cap.App)) is not null)
            return $"'{name}' is part of Windows, so a profile never caps its uploads.";
        if (cap.BitsPerSecond == 0)
            return $"An upload cap of 0 would stop {name} sending anything. Choose a speed above 0.";
        return null;
    }

    private static string DoesNotFit(CoreChoice cores) => cores == CoreChoice.VCache
        ? "Keeping the game on the V-Cache cores only fits a Ryzen 9 X3D with two CCDs (7900X3D, 7950X3D, 9900X3D or " +
          "9950X3D), and this PC's processor isn't one."
        : "Keeping the game on the P-cores only fits an Intel processor with P-cores and E-cores, and this PC's processor isn't one.";

    /// <summary>
    /// The changes that open the game's own process: its priority, Efficiency mode and cores. Each lasts until the
    /// process ends, so none is journaled. What the game refuses is reported in one plain problem and never tried another
    /// way. When its priority is refused, the registry route that applies from its next launch is offered instead.
    /// </summary>
    /// <returns>The id of the per-game tweak offered instead, or null.</returns>
    private string? ChangeGameProcess(GameProfile profile, int gamePid, InstalledGame? game, List<string> problems)
    {
        var refused = new List<(string What, string Why)>();
        if (profile.Priority is { } priority)
            TryOnGame(() => system.Processes.SetPriority(gamePid, ToProcessPriority(priority)), "priority", refused);
        if (profile.KeepOutOfEfficiencyMode)
            TryOnGame(() => system.Processes.SetEfficiencyMode(gamePid, on: false), "Efficiency mode", refused);
        if (CoresFor(profile, problems) is { } cpuSets)
            TryOnGame(() => system.Processes.SetCpuSets(gamePid, cpuSets), "cores", refused);
        if (refused.Count == 0)
            return null;

        var name = game?.Name ?? GameName(profile.ExePath);
        var what = refused.Select(r => r.What).ToList();
        var list = what.Count == 1 ? what[0] : $"{string.Join(", ", what[..^1])} or {what[^1]}";
        var why = string.Join("; ", refused.Select(r => r.Why.TrimEnd('.')).Distinct());
        var problem = $"Windows couldn't change {name}'s {list}: {why}. Some anti-cheats protect their game like this, so nothing else was tried.";
        var offer = what.Contains("priority") && profile.Priority is GamePriority.High or GamePriority.AboveNormal
            ? LaunchPriorityTweaks.HighPriorityAtLaunch
            : null;
        problems.Add(offer is null ? problem
            : $"{problem} To raise its priority anyway, turn on \"{offer.Template.Name}\" for {WinPath.FileName(profile.ExePath)} on the " +
              "Gaming page: Windows then starts it at High priority, from its next launch.");
        return offer?.Id;
    }

    /// <summary>Makes one change to the game's process; a failure is noted with Windows' own reason, and not retried.</summary>
    private void TryOnGame(Action change, string what, List<(string What, string Why)> refused)
    {
        try
        {
            change();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "The game refused a change to its {What}", what);
            refused.Add((what, ex.Message));
        }
    }

    /// <summary>
    /// The CPU sets to keep the game on, or null for every core: when the profile asks for none, or (with a problem
    /// noted) when this processor no longer offers its choice.
    /// </summary>
    private IReadOnlyList<int>? CoresFor(GameProfile profile, List<string> problems)
    {
        if (profile.Cores == CoreChoice.AllCores)
            return null;
        var sets = ReadCpuSets();
        if ((GameCores.Offered(system.System.Hardware, sets) == profile.Cores ? GameCores.SetsFor(profile.Cores, sets) : null) is { } ids)
            return ids;
        problems.Add(sets.Count == 0
            ? "Couldn't read which cores are which, so the game runs on every core."
            : $"{DoesNotFit(profile.Cores)} The game runs on every core.");
        return null;
    }

    /// <summary>Closes the profile's background apps, each as its own temporary change, except any the game needs.</summary>
    private void CloseApps(GameProfile profile, int gamePid, InstalledGame? game, List<string> problems)
    {
        if (profile.AppsToClose.Count == 0)
            return;
        var running = RunningNow();
        var gameTree = GameTree(gamePid, running ?? []);
        foreach (var app in profile.AppsToClose)
        {
            var name = WinPath.FileName(app);
            if (running?.Any(p => gameTree.Contains(p.Id) && p.ExePath is { } exe && WinPath.Same(exe, app)) == true)
                problems.Add($"{name} wasn't closed: the game started it, so closing it could close the game.");
            else if (IsLauncherNeededBy(game, app))
                problems.Add($"{name} wasn't closed: {game!.Name} needs Battle.net running.");
            else
                Note(ApplyTweak(CloseApp.Define(app, user), ApplyOptions.Default, temporary: true), problems);
        }
    }

    /// <summary>
    /// Lowers the apps running beside the game in its sign-in session from Normal to Below normal, as one temporary
    /// change. Apps at another priority were set that way on purpose (a recorder at High) and are left as they are, and
    /// so are services, which run in another session.
    /// </summary>
    private void LowerBackgroundApps(string gameExe, int gamePid, InstalledGame? game, List<string> problems)
    {
        if (RunningNow() is not { } running)
        {
            problems.Add("Couldn't lower background apps' priority: Windows didn't list the running apps. Nothing was changed.");
            return;
        }

        var session = running.FirstOrDefault(p => p.Id == gamePid)?.SessionId;
        var gameTree = GameTree(gamePid, running);
        var apps = running
            .Where(p => p.SessionId == session && p.Priority == ProcessPriority.Normal && !gameTree.Contains(p.Id))
            .Where(p => p.ExePath is { } exe && !WinPath.Same(exe, gameExe) && !IsLauncherNeededBy(game, exe) &&
                        HardRules.Violation(new ProcessTarget(exe)) is null)
            .Select(p => (p.Id, p.ExePath!))
            .ToList();
        if (apps.Count > 0)
            Note(ApplyTweak(LowerPriority.Define(gameExe, apps), ApplyOptions.Default, temporary: true), problems);
    }

    /// <summary>Every running process, or null (logged) when Windows doesn't list them.</summary>
    private IReadOnlyList<RunningProcess>? RunningNow()
    {
        try
        {
            return system.Processes.List();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Couldn't list the running apps");
            return null;
        }
    }

    /// <summary>The game's own processes: the game and everything it started, and everything those started.</summary>
    private static HashSet<int> GameTree(int gamePid, IReadOnlyList<RunningProcess> running)
    {
        var tree = new HashSet<int> { gamePid };
        var children = running.ToLookup(p => p.ParentId);
        var waiting = new Queue<int>([gamePid]);
        while (waiting.TryDequeue(out var parent))
        {
            foreach (var child in children[parent])
            {
                if (tree.Add(child.Id))
                    waiting.Enqueue(child.Id);
            }
        }
        return tree;
    }

    /// <summary>
    /// Whether the program is the launcher the game can't run without: Battle.net (its app and its update agent) for a
    /// game Battle.net installed. Blizzard's games and Call of Duty sign in through it.
    /// </summary>
    private static bool IsLauncherNeededBy(InstalledGame? game, string exePath) =>
        game?.Launcher == GameLauncher.BattleNet && exePath.Contains(@"\Battle.net\", StringComparison.OrdinalIgnoreCase);

    private static ProcessPriority ToProcessPriority(GamePriority priority) => priority switch
    {
        GamePriority.High => ProcessPriority.High,
        GamePriority.AboveNormal => ProcessPriority.AboveNormal,
        _ => ProcessPriority.Normal,
    };
}
