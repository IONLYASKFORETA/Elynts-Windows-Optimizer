using Elynt.Core.Drivers;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Logging;

namespace Elynt.Core;

/// <summary>
/// Graphics driver settings (#96) go through the ordinary tweak commands. This part names their group after the PC's
/// card, one group per GPU vendor, hides them where that vendor's driver settings can't be read, and tells the drift
/// check when a graphics driver was installed. Nothing here is vendor-specific: each vendor's driver plugs in as an
/// <see cref="IDriverSettings"/> in <see cref="SystemAdapters.DriverSettings"/>.
/// </summary>
public sealed partial class Engine
{
    // The cards' names don't change while a window is connected, like the overview's hardware.
    private IReadOnlyList<DisplayAdapter>? _displayAdapters;

    /// <summary>
    /// The header a vendor's driver settings sit under, such as "Graphics driver · NVIDIA GeForce RTX 3080", or the
    /// vendor's name when the card's can't be read.
    /// </summary>
    private string DriverGroup(GpuVendor vendor)
    {
        _displayAdapters ??= ReadDisplayAdapters();
        var card = _displayAdapters?.FirstOrDefault(adapter => adapter.Vendor == vendor)?.Name;
        return $"{GpuDriverTweaks.Group} · {card ?? DriverSettingStep.VendorName(vendor)}";
    }

    /// <summary>
    /// Why a driver setting doesn't fit this PC: its vendor's driver settings can't be read here. Checked on the tweak
    /// rather than its steps, so a per-game template, which has none, is hidden with the rest.
    /// </summary>
    private string? WhyNoDriverSettings(TweakDefinition tweak) =>
        tweak.DriverVendor is { } vendor ? DriverSettingStep.WhyNoSettings(system, vendor) : null;

    /// <summary>
    /// Whether the driver applies every change of this driver setting to a game that is already running, as it reports
    /// it now (Intel's driver says so per setting). Such a setting takes effect straight away, and its all-games value
    /// can go in a per-game profile. Asked each time, never kept: a driver update can change the answer. Never throws.
    /// </summary>
    private bool ChangesLive(TweakDefinition tweak) =>
        tweak.DriverVendor is not null && tweak.Steps.Count > 0 &&
        tweak.Steps.All(step => step is DriverSettingStep driver && driver.ChangesLive(system));

    /// <summary>One game's instance of a per-game tweak, whose value stays on that game until it is undone.</summary>
    private static bool IsOneGames(TweakDefinition tweak) => tweak.Id.Contains(PerGameTweak.Separator);

    /// <summary>
    /// Each graphics card with its driver's version, which any driver install changes, whether the app or the vendor's
    /// own app made it. Null when it can't be read, which never counts as a change.
    /// </summary>
    private string? GraphicsDrivers() => ReadDisplayAdapters() is { } adapters
        ? string.Join("; ", adapters.Select(adapter => $"{adapter.Name} {adapter.DriverVersion}"))
        : null;

    /// <summary>The display adapters from the driver inventory, or null when the PC has none to read or the read failed. Never throws.</summary>
    private IReadOnlyList<DisplayAdapter>? ReadDisplayAdapters()
    {
        try
        {
            return system.Drivers?.Inventory.DisplayAdapters();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Couldn't read the display adapters");
            return null;
        }
    }
}
