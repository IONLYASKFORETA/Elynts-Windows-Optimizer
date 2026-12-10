using System.Text.RegularExpressions;
using Elynt.Core.Games;
using Elynt.Core.Registry;

namespace Elynt.Core.Tweaks;

/// <summary>
/// Image File Execution Options: per-program settings Windows reads as a program starts, keyed by the .exe's file name,
/// not its path. The app writes only a program's PerfOptions (its CPU and disk priority at launch); the hard rules
/// refuse exploit protection and debugger values there.
/// </summary>
public static partial class ImageFileExecutionOptions
{
    public const string Key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";

    /// <summary>One PerfOptions value for the program at <paramref name="exePath"/>, which Windows matches by its file name.</summary>
    public static RegistryLocation PerfOption(string exePath, string valueName) =>
        new(RegistryRoot.LocalMachine, $@"{Key}\{WinPath.FileName(exePath)}\PerfOptions", valueName);

    /// <summary>Whether the key is a program's key under Image File Execution Options, or under it, in either registry view.</summary>
    public static bool IsProgramKey(string keyPath) => ProgramKey().IsMatch(keyPath);

    [GeneratedRegex(@"^SOFTWARE\\(WOW6432Node\\)?Microsoft\\Windows NT\\CurrentVersion\\Image File Execution Options\\[^\\]+", RegexOptions.IgnoreCase)]
    private static partial Regex ProgramKey();
}
