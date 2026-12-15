using Elynt.Core.Profiles;

namespace Elynt.Core.Tests.Profiles;

/// <summary>Running programs in memory, keyed by process id.</summary>
public sealed class FakeProcesses : IProcesses
{
    private readonly Dictionary<int, RunningProcess> _running = [];
    private readonly Dictionary<int, bool> _efficiencyMode = [];
    private readonly Dictionary<int, IReadOnlyList<int>> _cpuSets = [];
    private readonly HashSet<int> _refusing = [];
    private readonly Dictionary<int, int> _attempts = [];
    private int _nextId = 10_000;

    /// <summary>Every program started by <see cref="Start"/>, with the user it was started for.</summary>
    public List<(string ExePath, string User)> Started { get; } = [];

    /// <param name="parentId">The process that started it (the game, for one of the game's own children).</param>
    /// <param name="session">Its sign-in session: 1 for the signed-in user's apps, 0 for services.</param>
    public FakeProcesses Run(
        string exePath, int processId, int parentId = 0, int session = 1, ProcessPriority priority = ProcessPriority.Normal)
    {
        _running[processId] = new RunningProcess(processId, exePath, parentId, session, priority);
        return this;
    }

    public void Exit(int processId)
    {
        _running.Remove(processId);
        _efficiencyMode.Remove(processId);
        _cpuSets.Remove(processId);
    }

    /// <summary>The process refuses every change, as a game an anti-cheat protects may refuse the handle they need.</summary>
    public FakeProcesses Refuse(int processId)
    {
        _refusing.Add(processId);
        return this;
    }

    /// <summary>How many changes (priority, Efficiency mode, CPU sets) were asked of the process, refused ones included.</summary>
    public int Attempts(int processId) => _attempts.GetValueOrDefault(processId);

    /// <summary>The CPU sets the process is kept on; null while it may run on every core.</summary>
    public IReadOnlyList<int>? CpuSetsOf(int processId) => _cpuSets.GetValueOrDefault(processId);

    /// <summary>The process's priority, or null when it isn't running.</summary>
    public ProcessPriority? PriorityOf(int processId) => _running.TryGetValue(processId, out var p) ? p.Priority : null;

    /// <summary>Whether the process was put in Efficiency mode (true) or kept out of it (false); null while Windows decides.</summary>
    public bool? EfficiencyModeOf(int processId) => _efficiencyMode.TryGetValue(processId, out var on) ? on : null;

    public bool IsRunning(string exePath) =>
        _running.Values.Any(p => string.Equals(p.ExePath, exePath, StringComparison.OrdinalIgnoreCase));

    public void Close(string exePath)
    {
        foreach (var id in _running.Values.Where(p => string.Equals(p.ExePath, exePath, StringComparison.OrdinalIgnoreCase)).Select(p => p.Id).ToList())
            _running.Remove(id);
    }

    public void Start(string exePath, string user)
    {
        Started.Add((exePath, user));
        Run(exePath, _nextId++);
    }

    public IReadOnlyList<RunningProcess> List() => [.. _running.Values];

    public ProcessPriority? PriorityOf(int processId, string exePath) =>
        _running.TryGetValue(processId, out var p) && string.Equals(p.ExePath, exePath, StringComparison.OrdinalIgnoreCase) ? p.Priority : null;

    public void SetPriority(int processId, ProcessPriority priority) => Change(processId, p => p with { Priority = priority });

    public void SetEfficiencyMode(int processId, bool on) => Change(processId, p =>
    {
        _efficiencyMode[processId] = on;
        return p;
    });

    public void SetCpuSets(int processId, IReadOnlyList<int> cpuSetIds) => Change(processId, p =>
    {
        _cpuSets[processId] = cpuSetIds;
        return p;
    });

    private void Change(int processId, Func<RunningProcess, RunningProcess> change)
    {
        _attempts[processId] = Attempts(processId) + 1;
        if (!_running.TryGetValue(processId, out var process))
            throw new InvalidOperationException($"Process {processId} isn't running.");
        if (_refusing.Contains(processId))
            throw new UnauthorizedAccessException("Access is denied.");
        _running[processId] = change(process);
    }
}

/// <summary>The processor's CPU sets, as a test sets them.</summary>
public sealed class FakeCpuSets : ICpuSets
{
    public IReadOnlyList<CpuSet> Sets { get; set; } = [];

    public IReadOnlyList<CpuSet> Read() => Sets;
}

public sealed class FakeTimerResolution : ITimerResolution
{
    public bool Raised { get; private set; }

    public void Raise() => Raised = true;

    public void Release() => Raised = false;
}
