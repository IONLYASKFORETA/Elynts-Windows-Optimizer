using System.Text.RegularExpressions;
using Elynt.Core.Repair;

namespace Elynt.Core.Tests;

/// <summary>An in-memory PC for repair tools: scripted program output and a set of files per folder.</summary>
public sealed class FakeRepairSystem : IRepairSystem
{
    // Exit codes that stand for what a script does instead of exiting.
    private const int Throws = int.MinValue;
    private const int Hangs = int.MaxValue;
    private const int Held = int.MaxValue - 1;

    private readonly List<(string Prefix, int ExitCode, string[] Lines)> _scripts = [];
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _files = new(StringComparer.OrdinalIgnoreCase);

    public string SystemDrive { get; set; } = "C:";

    /// <summary>
    /// Every program run, as "program arg1 arg2", every folder cleared, as "clear ...", and every app reset, as
    /// "reset-app Package as user", in order.
    /// </summary>
    public List<string> Actions { get; } = [];

    /// <summary>Runs whose command line starts with <paramref name="commandPrefix"/> print these lines and exit with this code. Unscripted runs print nothing and exit 0.</summary>
    public void Script(string commandPrefix, int exitCode, params string[] lines) => _scripts.Insert(0, (commandPrefix, exitCode, lines));

    /// <summary>Runs whose command line starts with this prefix throw, as if the program were missing.</summary>
    public void Missing(string commandPrefix) => _scripts.Insert(0, (commandPrefix, Throws, []));

    /// <summary>The next run with this prefix blocks until cancelled.</summary>
    public void Hang(string commandPrefix) => _scripts.Insert(0, (commandPrefix, Hangs, []));

    /// <summary>
    /// Runs with this prefix print these lines, then wait for <see cref="Release"/> before they exit 0: a repair caught
    /// part-way, as the screenshot tour shows one.
    /// </summary>
    public void Hold(string commandPrefix, params string[] lines) => _scripts.Insert(0, (commandPrefix, Held, lines));

    /// <summary>Lets every held run, and every one still to come, finish.</summary>
    public void Release() => _release.TrySetResult();

    public void AddFile(RepairFolder root, string path, bool inUse = false)
    {
        _files[Key(root, path)] = inUse;
        var folder = Path.GetDirectoryName(path.Replace('\\', '/'))?.Replace('/', '\\') ?? "";
        while (true)
        {
            _folders.Add(Key(root, folder));
            if (folder.Length == 0)
                break;
            folder = Path.GetDirectoryName(folder.Replace('\\', '/'))?.Replace('/', '\\') ?? "";
        }
    }

    public bool FileExists(RepairFolder root, string path) => _files.ContainsKey(Key(root, path));

    public Task<int> RunAsync(ProgramRun run, Action<string> output, CancellationToken cancellation) =>
        RunScriptedAsync(run.ToString(), run.Program, output, cancellation);

    /// <summary>Scripted like a program run, with the command line "reset-app Package".</summary>
    public Task<int> ResetAppAsync(string packageName, string user, Action<string> output, CancellationToken cancellation) =>
        RunScriptedAsync($"reset-app {packageName}", packageName, output, cancellation, $" as {user}");

    private async Task<int> RunScriptedAsync(
        string commandLine, string program, Action<string> output, CancellationToken cancellation, string asUser = "")
    {
        Actions.Add(commandLine + asUser);
        var script = _scripts.FirstOrDefault(s => commandLine.StartsWith(s.Prefix, StringComparison.OrdinalIgnoreCase));
        if (script.Prefix is null)
            return 0;
        if (script.ExitCode == Throws)
            throw new FileNotFoundException($"{program} wasn't found.");
        if (script.ExitCode == Hangs)
        {
            await Task.Delay(Timeout.Infinite, cancellation);
        }
        foreach (var line in script.Lines)
            output(line);
        if (script.ExitCode == Held)
        {
            await _release.Task.WaitAsync(cancellation);
            return 0;
        }
        return script.ExitCode;
    }

    public bool FolderExists(RepairFolder root, string relativePath, string user) => _folders.Contains(Key(root, relativePath));

    public FolderClearResult ClearFolder(RepairFolder root, string relativePath, string pattern, bool includeSubfolders, string user)
    {
        Actions.Add($@"clear {root}\{relativePath}\{pattern}{(includeSubfolders ? " (with subfolders)" : "")}");
        var prefix = Key(root, relativePath) + @"\";
        var match = new Regex("^" + Regex.Escape(pattern).Replace(@"\*", ".*") + "$", RegexOptions.IgnoreCase);
        int removed = 0, inUse = 0;
        foreach (var (file, locked) in _files.ToList())
        {
            if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            var rest = file[prefix.Length..];
            if (rest.Contains('\\') && !includeSubfolders)
                continue;
            if (!match.IsMatch(rest.Split('\\')[^1]))
                continue;
            if (locked)
            {
                inUse++;
                continue;
            }
            _files.Remove(file);
            removed++;
        }
        return new(removed, inUse);
    }

    private static string Key(RepairFolder root, string path) => path.Length == 0 ? $"{root}" : $@"{root}\{path}";
}
