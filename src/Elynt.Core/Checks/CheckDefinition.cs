using Elynt.Core.Bios;
using Elynt.Core.Games;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Checks;

/// <summary>
/// One check in the check catalogue: what it reads and where, what it can cost, its evidence, its fix, which PCs it
/// fits, and how it judges what it read. A check only reads; it never changes anything.
/// </summary>
/// <param name="Id">A stable id, e.g. "display.refresh-rate". Dismissals and row keys start with it.</param>
/// <param name="Name">Its own name, e.g. "Refresh rate", used when it can't say more.</param>
/// <param name="Area">The part of the PC it is about: "Display", "Storage", "Power".</param>
/// <param name="Reads">What it reads, in words.</param>
/// <param name="Judge">
/// Reads and judges: one outcome per thing it is about (each monitor, each drive), or none when there is nothing to
/// judge here. A read that throws makes the check "can't tell".
/// </param>
public sealed record CheckDefinition(
    string Id,
    string Name,
    string Area,
    string Reads,
    CheckRunsIn RunsIn,
    CheckCost Cost,
    string Evidence,
    IReadOnlyList<Source> Sources,
    CheckFix Fix,
    Func<CheckReading, IEnumerable<CheckOutcome>> Judge)
{
    /// <summary>Which PCs it fits; laptops skip a check that doesn't fit them.</summary>
    public CheckFits Fits { get; init; } = new();

    /// <summary>
    /// For a check that runs during a game: how it judges what the service read while one game ran, after the game
    /// closes. Its <see cref="Judge"/> then shows what this found in the last game. Null for every other check.
    /// </summary>
    public Func<PlayReadings, IEnumerable<CheckOutcome>>? JudgePlay { get; init; }

    /// <summary>
    /// For a check that runs during a game: whether its finding leaves the game's play session out of before-and-after,
    /// as throttling does, since it changed the frames. A big transfer costs the connection rather than frames, so its
    /// session stays in, and its report names the transfer instead.
    /// </summary>
    public bool LeavesSessionOut { get; init; } = true;
}

/// <summary>
/// What the checks read from: the window's readings of the desktop and the service's own adapters. The service's
/// reads are made once each, on first use, so the checks share them.
/// </summary>
public sealed class CheckReading(
    SystemAdapters system,
    DesktopReadings desktop,
    Func<IReadOnlyList<InstalledGame>> games,
    Func<string, TweakState?> tweakState,
    Func<PlayCheckResults?>? lastGame = null)
{
    private PlayCheckResults? _lastGame;
    private bool _readLastGame;
    private IReadOnlyList<InstalledGame>? _games;
    private IReadOnlyList<Volume>? _volumes;
    private IReadOnlyList<MemoryModule>? _memory;
    private IReadOnlyList<GpuLinkReading>? _cards;
    private IReadOnlyList<Connection.NetworkAdapterReading>? _networkAdapters;

    public SystemAdapters System => system;

    public DesktopReadings Desktop => desktop;

    /// <summary>The monitors and graphics chips the window read. Throws, with the window's reason, when it couldn't.</summary>
    public DisplaySetup Displays => desktop.Displays ??
        throw new InvalidOperationException(desktop.DisplaysProblem ?? "The window couldn't read the monitors.");

    /// <summary>Every installed game the app found, the ones added by hand included.</summary>
    public IReadOnlyList<InstalledGame> Games => _games ??= games();

    /// <summary>The fixed drives, or null when this PC's drives can't be read from here.</summary>
    public IReadOnlyList<Volume>? Volumes => system.Disks is { } disks ? _volumes ??= disks.Volumes() : null;

    /// <summary>
    /// The memory sticks the firmware lists, or null when this PC's hardware can't be read from here. Throws, with the
    /// reason, when the read fails.
    /// </summary>
    public IReadOnlyList<MemoryModule>? Memory => system.Hardware is { } hardware ? _memory ??= hardware.Read().Memory : null;

    /// <summary>Every graphics card the GPU vendors' drivers list, with their Resizable BAR and best PCIe links.</summary>
    public IReadOnlyList<GpuLinkReading> GraphicsCards => _cards ??= [.. system.GpuLinks.SelectMany(links => links.Cards())];

    /// <summary>The PC's network adapters, physical and virtual, or null when this PC's network can't be read from here.</summary>
    public IReadOnlyList<Connection.NetworkAdapterReading>? NetworkAdapters =>
        system.Network is { } network ? _networkAdapters ??= network.Interfaces.Adapters() : null;

    /// <summary>A tweak's state on this PC, or null when the catalogue has no such tweak.</summary>
    public TweakState? StateOf(string tweakId) => tweakState(tweakId);

    /// <summary>What the checks that run during a game found in the last game played on this PC, or null before any.</summary>
    public PlayCheckResults? LastGame
    {
        get
        {
            if (!_readLastGame)
            {
                _lastGame = lastGame?.Invoke();
                _readLastGame = true;
            }
            return _lastGame;
        }
    }
}
