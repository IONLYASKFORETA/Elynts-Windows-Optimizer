using Elynt.Core.Checks;

namespace Elynt.Core.Tests.Checks;

/// <summary>Monitors and graphics chips in memory, as the window would read them from Windows.</summary>
public sealed class FakeDisplays : IDisplays
{
    public static GraphicsChip GraphicsCard { get; } = new("NVIDIA GeForce RTX 3080", Integrated: false);

    public static GraphicsChip ProcessorGraphics { get; } = new("AMD Radeon(TM) Graphics", Integrated: true);

    public List<DisplayReading> Displays { get; } = [];

    /// <summary>The graphics chips Windows lists. Every chip a monitor is on is listed too.</summary>
    public List<GraphicsChip> Chips { get; } = [];

    /// <summary>Set to make reading fail, as when Windows won't say.</summary>
    public Exception? Fails { get; set; }

    public DisplaySetup Read() =>
        Fails is { } failure ? throw failure : new([.. Displays], [.. Chips.Union(Displays.Select(d => d.Chip).OfType<GraphicsChip>())]);

    /// <summary>What the window sends with the request to list the checks.</summary>
    public DesktopReadings Readings() => new(Read());

    /// <summary>
    /// Adds a monitor running at <paramref name="hz"/>, offered <paramref name="offers"/> at its resolution (and 60 Hz at
    /// a lower one), on the graphics card unless another chip is given. The first one added is the main display.
    /// </summary>
    public FakeDisplays Monitor(
        string name, double hz, double[] offers, GraphicsChip? chip = null, bool onUnknownChip = false, bool? main = null,
        bool @internal = false, int width = 2560, int height = 1440, IEnumerable<DisplayMode>? moreModes = null)
    {
        var modes = offers.Select(rate => new DisplayMode(width, height, rate))
            .Append(new DisplayMode(1920, 1080, 60))
            .Concat(moreModes ?? [])
            .ToList();
        Displays.Add(new DisplayReading(
            $@"\\?\DISPLAY#{name.Replace(' ', '_')}#{Displays.Count}", name, main ?? Displays.Count == 0, @internal,
            new DisplayMode(width, height, hz), modes, onUnknownChip ? null : chip ?? GraphicsCard));
        return this;
    }
}
