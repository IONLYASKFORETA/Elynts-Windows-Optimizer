using Elynt.Core.Drivers;
using Elynt.Core.Journal;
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

    /// <summary>
    /// Makes a change through the Undo history. A driver setting whose clash group holds another of the app's changes,
    /// still in place, would have the driver switch that one off (AMD's Anti-Lag when Chill goes on); one that sets the
    /// same value as another of the app's changes, for the same games, would write over it (a second frame cap for a
    /// game). That change is undone first, so the drift check never takes it for a change made outside the app and
    /// neither undo refuses later, and it is put back if this change fails.
    /// </summary>
    private ChangeOutcome MakeOverClashes(TweakDefinition tweak, ChangeWording wording, bool temporary, JournalEntry? replacing)
    {
        var undone = new List<TweakDefinition>();
        var replaced = ReplacedChanges(tweak);
        foreach (var other in replaced.Concat(ClashingChanges(tweak)))
        {
            var result = UndoTweak(other.Id, ChangeWording.Tweak);
            if (!result.Succeeded)
            {
                PutBack(undone);
                return new(false, $"{wording.CouldNot}, because the app's change for {other.Name} couldn't be undone first. {result.Message}");
            }
            undone.Add(other);
        }

        var made = History.Make(tweak, wording, temporary, replacing);
        if (undone.Count == 0)
            return made;
        if (!made.Succeeded)
        {
            PutBack(undone);
            return made;
        }
        string Names(IEnumerable<TweakDefinition> changes) => string.Join(" and ", changes.Select(other => $"\"{other.Name}\""));
        var instead = undone.Where(replaced.Contains).ToList();
        var switchedOff = undone.Except(instead).ToList();
        var message = made.Message;
        if (instead.Count > 0)
            message += $" It takes the place of {Names(instead)}, so the app undid that change first.";
        if (switchedOff.Count > 0)
            message += $" The graphics driver switches off {Names(switchedOff)} with this, so the app undid its change for {(switchedOff.Count == 1 ? "it" : "them")} first.";
        return made with { Message = message };
    }

    /// <summary>
    /// The app's own changes, still in place, that set the same driver setting for the same games as this change, to
    /// another value: one game's frame cap when another cap is set for it. Never throws.
    /// </summary>
    private List<TweakDefinition> ReplacedChanges(TweakDefinition tweak)
    {
        var steps = tweak.Steps.OfType<DriverSettingStep>().ToList();
        if (steps.Count == 0)
            return [];
        var found = new List<TweakDefinition>();
        try
        {
            foreach (var id in History.WithChanges())
            {
                if (id == tweak.Id || History.Newest(id) is not { Status: EntryStatus.Applied } entry ||
                    History.Resolve(id, entry) is not { } other || found.Contains(other))
                    continue;
                var sameSetting = other.Steps.OfType<DriverSettingStep>().Any(theirs => steps.Any(step =>
                    theirs.Vendor == step.Vendor && theirs.Setting == step.Setting && theirs.Value != step.Value &&
                    string.Equals(theirs.Game, step.Game, StringComparison.OrdinalIgnoreCase)));
                if (sameSetting && Detect(other) == TweakState.On)
                    found.Add(other);
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Couldn't read the app's changes to the same driver settings as {Tweak}", tweak.Id);
        }
        return found;
    }

    /// <summary>The app's changes undone for a clash go back on when the change they made way for fails.</summary>
    private void PutBack(IReadOnlyList<TweakDefinition> undone)
    {
        foreach (var other in undone)
            ApplyTweak(other, ApplyOptions.Default with { ConfirmWarning = true });
    }

    /// <summary>
    /// The app's own changes, still in place, that this driver setting change would have the driver switch off: a
    /// setting in its clash group that the app turned on. Never throws: a driver that can't be read here fails the
    /// change itself, with its own reason.
    /// </summary>
    private List<TweakDefinition> ClashingChanges(TweakDefinition tweak)
    {
        var found = new List<TweakDefinition>();
        try
        {
            foreach (var step in tweak.Steps.OfType<DriverSettingStep>())
            {
                if (DriverSettingStep.WhyNoSettings(system, step.Vendor) is not null)
                    continue;
                var settings = DriverSettingStep.Settings(system, step.Vendor);
                var clashes = settings.Clashes(step.Setting);
                if (clashes.Count == 0)
                    continue;
                foreach (var id in History.WithChanges())
                {
                    if (id == tweak.Id || History.Newest(id) is not { Status: EntryStatus.Applied } entry ||
                        History.Resolve(id, entry) is not { } other || found.Contains(other))
                        continue;
                    var switchedOff = other.Steps.OfType<DriverSettingStep>().Any(theirs =>
                        theirs.Vendor == step.Vendor && theirs.Game == step.Game && clashes.Contains(theirs.Setting) &&
                        settings.Read(theirs.Setting, theirs.Game) is var now &&
                        settings.AfterClash(theirs.Setting, now, step.Setting, step.Value) != now);
                    if (switchedOff && Detect(other) == TweakState.On)
                        found.Add(other);
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Couldn't read the driver settings that clash with {Tweak}", tweak.Id);
        }
        return found;
    }

    public long DriverSettingsChanges() => system.DriverSettings.Sum(ChangesReported);

    /// <summary>The changes one driver has reported, or none when it can't say. Never throws.</summary>
    private long ChangesReported(IDriverSettings settings)
    {
        try
        {
            return settings.ChangesReported;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Couldn't read how many changes {Vendor}'s driver reported", settings.Vendor);
            return 0;
        }
    }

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
