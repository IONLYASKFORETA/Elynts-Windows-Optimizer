using Elynt.Core.Journal;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Drivers;

/// <summary>
/// One GPU vendor's graphics driver settings: the values its own app (the NVIDIA app or Control Panel, AMD Software,
/// Intel Graphics Software) sets for all games or for one game. Each vendor's driver has one adapter behind this, so
/// the driver setting step, its record and the Gaming page's "Graphics driver" group work the same for every vendor.
/// Every read is fresh from the driver and every change is saved straight away, so a value set in the vendor's app a
/// moment before is never lost.
/// </summary>
public interface IDriverSettings
{
    GpuVendor Vendor { get; }

    /// <summary>Why this driver's settings can't be read on this PC right now (no driver, or it didn't start), or null when they can.</summary>
    string? UnavailableReason { get; }

    /// <summary>One setting as the driver holds it now, for all games (<paramref name="game"/> null) or for one game's .exe.</summary>
    DriverSettingState Read(uint setting, string? game);

    /// <summary>Sets a value for all games, or on one game's own driver profile, which is made for it when it has none.</summary>
    void Write(uint setting, string? game, uint value);

    /// <summary>
    /// Puts back a state <see cref="Read"/> returned: the earlier value, the vendor's predefined value or the inherited
    /// state. For one game, a driver profile the app made for it is deleted once nothing is set on it any more; a
    /// profile the app didn't make is never deleted.
    /// </summary>
    void Restore(uint setting, string? game, DriverSettingState before);

    /// <summary>
    /// Why this PC's driver doesn't offer the setting, for all games (<paramref name="game"/> null) or for one game, or
    /// null when it does. A driver that reports what it offers (Intel's) is asked; the others offer a fixed list.
    /// </summary>
    string? WhyNotOffered(uint setting, string? game) => null;

    /// <summary>
    /// Whether a change reaches a game that is already running, as the driver reports it now, so a per-game profile
    /// can switch it on and off while the game runs. NVIDIA's driver reads its settings when a game starts.
    /// </summary>
    bool ChangesLive(uint setting) => false;

    /// <summary>
    /// The settings that can't be on together with this one, which the driver switches off when this one goes on: a
    /// clash group (AMD's Anti-Lag and Chill, Chill and Boost, Enhanced Sync and VSync). A change to this setting saves
    /// them with it, and undo puts the whole group back as one change. The other vendors' drivers have none.
    /// </summary>
    IReadOnlyList<uint> Clashes(uint setting) => [];

    /// <summary>
    /// The state a clashing setting is left in once <paramref name="setting"/> is set to <paramref name="value"/>:
    /// switched off with its own values kept, when the value turns the setting on, or as it was.
    /// </summary>
    DriverSettingState AfterClash(uint clashing, DriverSettingState before, uint setting, uint value) => before;

    /// <summary>
    /// How many times the driver has reported a change to its settings, by anyone, since the app started listening.
    /// AMD's driver reports each one (ADLX's settings-changed event), so drift shows as it happens; the others report
    /// none, and the drift check reads them.
    /// </summary>
    long ChangesReported => 0;
}

/// <summary>Where a driver setting's value comes from.</summary>
public enum DriverSettingSource
{
    /// <summary>A value set on this profile: by the app, the vendor's own app or another tool.</summary>
    Set,

    /// <summary>The vendor's own value for this profile, shipped with the driver (NVIDIA ships profiles for many games).</summary>
    Predefined,

    /// <summary>Nothing on this profile: the value comes from the all-games settings or the driver's own default.</summary>
    Inherited,
}

/// <summary>One driver setting as the driver holds it.</summary>
/// <param name="Value">The value in effect, or null when the driver has none for it at all.</param>
public sealed record DriverSettingState(uint? Value, DriverSettingSource Source);

/// <summary>
/// A tweak step that sets one graphics driver setting, for all games (a whole-PC change) or for one game (a per-game
/// tweak). The vendor's adapter in <see cref="SystemAdapters.DriverSettings"/> does the reading and writing.
/// </summary>
/// <param name="SettingName">The setting's name in the vendor's own app, for the detail pane and messages.</param>
/// <param name="ValueName">The value's name in the vendor's own app, e.g. "Force off".</param>
/// <param name="Game">One game's full .exe path, or null for all games.</param>
public sealed record DriverSettingStep(
    GpuVendor Vendor, uint Setting, string SettingName, uint Value, string ValueName, string? Game = null) : TweakStep
{
    public override ChangeTarget Target => new DriverSettingTarget(Vendor, Setting, Value, Game);

    public override string DescribeChange() =>
        $"Set {VendorName(Vendor)}'s driver setting \"{SettingName}\" (0x{Setting:X8}) to {ValueName} ({Value}) " +
        (Game is null ? "for all games" : $"in the driver profile for {Game}");

    public override string? WhyNotHere(SystemAdapters system) =>
        WhyNoSettings(system, Vendor) ?? Settings(system, Vendor).WhyNotOffered(Setting, Game);

    /// <summary>Whether the driver applies this change to a game that is already running, as it reports it now. Never throws.</summary>
    public bool ChangesLive(SystemAdapters system) => WhyNoSettings(system, Vendor) is null && Settings(system, Vendor).ChangesLive(Setting);

    public override bool IsApplied(SystemAdapters system) => Holds(Settings(system, Vendor).Read(Setting, Game), Value, Game);

    /// <summary>Saves the setting, and each setting in its clash group with the state this change leaves it in.</summary>
    public override StepRecord Capture(SystemAdapters system)
    {
        var settings = Settings(system, Vendor);
        return new DriverSettingRecord(Vendor, Setting, SettingName, Value, Game, settings.Read(Setting, Game))
        {
            Clashing = [.. settings.Clashes(Setting).Select(other => Clash(settings, other))],
        };
    }

    private ClashingSetting Clash(IDriverSettings settings, uint other)
    {
        var before = settings.Read(other, Game);
        return new(other, before, settings.AfterClash(other, before, Setting, Value));
    }

    public override void Apply(SystemAdapters system) => Settings(system, Vendor).Write(Setting, Game, Value);

    /// <summary>
    /// Whether the driver holds <paramref name="value"/>. For one game it must be on the game's own profile: a value
    /// the game only inherits from the all-games settings goes when they change.
    /// </summary>
    internal static bool Holds(DriverSettingState state, uint value, string? game) =>
        state.Value == value && (game is null || state.Source != DriverSettingSource.Inherited);

    /// <summary>Why this vendor's driver settings can't be changed on this PC, or null when they can.</summary>
    internal static string? WhyNoSettings(SystemAdapters system, GpuVendor vendor) =>
        system.DriverSettings.FirstOrDefault(settings => settings.Vendor == vendor) is { } found
            ? found.UnavailableReason
            : $"This PC has no {VendorName(vendor)} graphics driver whose settings the app can change.";

    internal static IDriverSettings Settings(SystemAdapters system, GpuVendor vendor) =>
        system.DriverSettings.FirstOrDefault(settings => settings.Vendor == vendor && settings.UnavailableReason is null)
        ?? throw new InvalidOperationException(WhyNoSettings(system, vendor) ?? $"{VendorName(vendor)}'s driver settings can't be read.");

    /// <summary>The vendor as a gamer knows it: "NVIDIA", "AMD", "Intel".</summary>
    public static string VendorName(GpuVendor vendor) => vendor switch
    {
        GpuVendor.Nvidia => "NVIDIA",
        GpuVendor.Amd => "AMD",
        GpuVendor.Intel => "Intel",
        _ => "the graphics card's",
    };
}

/// <summary>What a driver setting held before the app set it, and the value the app set.</summary>
/// <param name="After">The value the app set.</param>
public sealed record DriverSettingRecord(
    GpuVendor Vendor, uint Setting, string SettingName, uint After, string? Game, DriverSettingState Before) : StepRecord
{
    /// <summary>
    /// The settings in its clash group, saved with it, so undo puts the whole group back as one change. Empty for a
    /// setting without one, and in journals from before clash groups.
    /// </summary>
    public IReadOnlyList<ClashingSetting> Clashing { get; init; } = [];

    /// <summary>The driver keeps one settings database for the PC, game profiles included, not one per account.</summary>
    public override bool AffectsEveryAccount() => true;

    /// <summary>
    /// The setting still holds the app's value, or what was there before (the change was interrupted), and each
    /// setting in its clash group is as the change left it or as it was; anything else was set by the vendor's own app
    /// or another tool, which undo never overwrites.
    /// </summary>
    public override string? FindConflict(SystemAdapters system)
    {
        var settings = DriverSettingStep.Settings(system, Vendor);
        var now = settings.Read(Setting, Game);
        var vendorsApp = $"{DriverSettingStep.VendorName(Vendor)}'s own app";
        if (!DriverSettingStep.Holds(now, After, Game) && now != Before)
            return $"\"{SettingName}\" was changed in {vendorsApp} or by another tool since the app set it.";
        return Clashing.Any(other => settings.Read(other.Setting, Game) is var state && state != other.Before && state != other.After)
            ? $"A setting that can't be on together with \"{SettingName}\" was changed in {vendorsApp} or by another tool since the app set it."
            : null;
    }

    /// <summary>Turns off what the app turned on, then writes back the rest of its clash group as it was.</summary>
    public override void Undo(SystemAdapters system)
    {
        var settings = DriverSettingStep.Settings(system, Vendor);
        settings.Restore(Setting, Game, Before);
        foreach (var other in Clashing)
            settings.Restore(other.Setting, Game, other.Before);
    }
}

/// <summary>A setting in a driver setting's clash group, as it was before the change and as the change leaves it.</summary>
/// <param name="After">What the driver leaves it as: switched off when the change turns its setting on, else as it was.</param>
public sealed record ClashingSetting(uint Setting, DriverSettingState Before, DriverSettingState After);
