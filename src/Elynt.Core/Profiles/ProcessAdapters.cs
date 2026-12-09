namespace Elynt.Core.Profiles;

/// <summary>A process's priority class, as Windows names them.</summary>
public enum ProcessPriority
{
    Idle,
    BelowNormal,
    Normal,
    AboveNormal,
    High,
    Realtime,
}

/// <summary>One running process, as listed for picking background apps and finding the game's own children.</summary>
/// <param name="ExePath">Its .exe, or null when Windows won't say (a protected process), so it is never touched.</param>
/// <param name="ParentId">The process that started it.</param>
/// <param name="SessionId">The sign-in session it runs in; services run in session 0.</param>
public sealed record RunningProcess(int Id, string? ExePath, int ParentId, int SessionId, ProcessPriority Priority);

/// <summary>
/// Running programs, for per-game profiles: closing background apps or lowering their priority during a game, and
/// setting the game's own priority, Efficiency mode and cores.
/// </summary>
public interface IProcesses
{
    /// <summary>Whether any process is running from this .exe.</summary>
    bool IsRunning(string exePath);

    /// <summary>Closes every process running from this .exe.</summary>
    void Close(string exePath);

    /// <summary>Starts the .exe as <paramref name="user"/>, in their signed-in session.</summary>
    void Start(string exePath, string user);

    /// <summary>Every running process.</summary>
    IReadOnlyList<RunningProcess> List();

    /// <summary>
    /// The priority of the process with this id while it still runs from this .exe; null once it has closed (its id may
    /// belong to another program by then).
    /// </summary>
    ProcessPriority? PriorityOf(int processId, string exePath);

    void SetPriority(int processId, ProcessPriority priority);

    /// <summary>
    /// Puts the process in Windows' Efficiency mode (EcoQoS: low clocks, efficient cores), or with <paramref name="on"/>
    /// false keeps it out even when Windows would choose it. It lasts until the process ends.
    /// </summary>
    void SetEfficiencyMode(int processId, bool on);

    /// <summary>
    /// Keeps the process's threads on these CPU sets (SetProcessDefaultCpuSets), or on every core again when the list is
    /// empty. It lasts until the process ends.
    /// </summary>
    void SetCpuSets(int processId, IReadOnlyList<int> cpuSetIds);
}

/// <summary>
/// The system timer's resolution. The request belongs to the service's own process, so it ends by itself if the
/// service stops, and nothing about it needs journaling.
/// </summary>
public interface ITimerResolution
{
    /// <summary>Asks for the finest resolution (0.5 ms).</summary>
    void Raise();

    /// <summary>Drops the request, so Windows goes back to its default.</summary>
    void Release();
}

/// <summary>For PCs where processes can't be managed: nothing runs, so nothing is closed.</summary>
public sealed class NoProcesses : IProcesses
{
    public bool IsRunning(string exePath) => false;

    public void Close(string exePath) { }

    public void Start(string exePath, string user) =>
        throw new InvalidOperationException("Programs can't be started on this PC.");

    public IReadOnlyList<RunningProcess> List() => [];

    public ProcessPriority? PriorityOf(int processId, string exePath) => null;

    public void SetPriority(int processId, ProcessPriority priority) =>
        throw new InvalidOperationException("Process priority can't be changed on this PC.");

    public void SetEfficiencyMode(int processId, bool on) =>
        throw new InvalidOperationException("Efficiency mode can't be changed on this PC.");

    public void SetCpuSets(int processId, IReadOnlyList<int> cpuSetIds) =>
        throw new InvalidOperationException("A program's cores can't be chosen on this PC.");
}

public sealed class NoTimerResolution : ITimerResolution
{
    public void Raise() => throw new InvalidOperationException("The timer resolution can't be changed on this PC.");

    public void Release() { }
}
