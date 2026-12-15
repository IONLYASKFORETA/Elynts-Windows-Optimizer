namespace Elynt.Core.Checks;

/// <summary>
/// The monitors on the signed-in user's desktop and the graphics chips Windows lists. Read in the window: the service
/// runs in session 0 and can't see the user's desktop.
/// </summary>
public interface IDisplays
{
    /// <summary>Reads every active monitor and graphics chip. Throws when Windows won't say.</summary>
    DisplaySetup Read();
}

/// <summary>A mode Windows offers a monitor, or the one it runs now.</summary>
/// <param name="RefreshHz">The refresh rate, e.g. 59.94 or 165.</param>
public sealed record DisplayMode(int Width, int Height, double RefreshHz, bool Interlaced = false);

/// <summary>A graphics chip, as DirectX names it.</summary>
/// <param name="Integrated">Built into the processor (shares the PC's memory), as opposed to a graphics card.</param>
public sealed record GraphicsChip(string Name, bool Integrated);

/// <summary>One active monitor as the window read it.</summary>
/// <param name="Id">The monitor's own device path, so a dismissal follows the monitor whichever port it is on.</param>
/// <param name="Name">The monitor's name, e.g. "LG 27GL850".</param>
/// <param name="Main">Windows' main display, where games open by default.</param>
/// <param name="Internal">A laptop's built-in screen.</param>
/// <param name="Current">The mode it runs now.</param>
/// <param name="Modes">Every mode Windows offers it, interlaced ones included.</param>
/// <param name="Chip">The graphics chip that drives it, or null when Windows didn't say (a USB display adapter).</param>
public sealed record DisplayReading(
    string Id, string Name, bool Main, bool Internal, DisplayMode Current, IReadOnlyList<DisplayMode> Modes, GraphicsChip? Chip);

/// <summary>Every active monitor, and every graphics chip Windows lists as working hardware.</summary>
public sealed record DisplaySetup(IReadOnlyList<DisplayReading> Displays, IReadOnlyList<GraphicsChip> Chips);

/// <summary>
/// What the window read of the desktop for the checks that need it, sent with the request to list the checks.
/// </summary>
/// <param name="Displays">The monitors and graphics chips, or null when they couldn't be read.</param>
/// <param name="DisplaysProblem">Why the monitors couldn't be read, when they couldn't.</param>
public sealed record DesktopReadings(DisplaySetup? Displays, string? DisplaysProblem = null);
