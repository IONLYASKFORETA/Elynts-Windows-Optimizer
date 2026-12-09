using Elynt.Core.Games;
using Elynt.Core.Registry;

namespace Elynt.Core.Tweaks;

/// <summary>
/// The registry route to a game's priority, offered when a per-game profile can't set it on the running game (#95):
/// Windows sets the priority itself as the game starts, so nothing opens the running game's process.
/// </summary>
public static class LaunchPriorityTweaks
{
    private const string ImageFileExecutionOptions = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";

    /// <summary>CpuPriorityClass 3 is High.</summary>
    private const uint High = 3;

    /// <summary>
    /// Writes only the PerfOptions priority value under the game's Image File Execution Options key, never a debugger or
    /// any other value there. That key is named after the .exe's file name, not its path.
    /// </summary>
    public static PerGameTweak HighPriorityAtLaunch { get; } = new(
        new TweakDefinition(
            Id: "gaming.high-priority-at-launch",
            Section: Sections.Gaming,
            Name: "Start a game at high priority",
            WhatItDoes:
                "Has Windows start one game at High priority every time it launches. Choose the game's .exe. It is for " +
                "a game that refuses a per-game profile's priority change while it runs, as some anti-cheats make it: " +
                "Windows sets this itself as the game starts. Windows keeps it by the .exe's file name, so another " +
                "program with the same file name starts at High priority too. The game picks it up the next time it starts.",
            Evidence:
                "Windows reads the priority from the CpuPriorityClass value under the program's PerfOptions key in Image " +
                "File Execution Options as the program starts, where 3 means High. Microsoft documents the priority " +
                "classes; this value is documented by the community, not by Microsoft. A higher priority only helps when " +
                "other programs compete for the processor. Anti-cheats don't object to it, because Windows applies it, " +
                "not the app inside the game. When it helps: a game whose anti-cheat refuses the profile's priority " +
                "change, on a PC with busy background apps.",
            Sources:
            [
                new("Microsoft: Scheduling priorities", "https://learn.microsoft.com/en-us/windows/win32/procthread/scheduling-priorities"),
            ],
            Tier: EvidenceTier.Situational,
            Undo:
                "Puts back exactly the value that was there before (normally none), so the game starts at Normal " +
                "priority again from its next launch.",
            Steps: [])
        {
            Summary = "Has Windows start a game at High priority from its next launch, for a game that refuses a profile's priority change.",
            TakesEffect = TakesEffect.NextGameStart,
        },
        exePath =>
        [
            new RegistryValueStep(
                new(RegistryRoot.LocalMachine, $@"{ImageFileExecutionOptions}\{WinPath.FileName(exePath)}\PerfOptions", "CpuPriorityClass"),
                RegistryValue.DWord(High)),
        ]);

    /// <summary>Tweaks applied one game at a time.</summary>
    public static IReadOnlyList<PerGameTweak> PerGame { get; } = [HighPriorityAtLaunch];
}
