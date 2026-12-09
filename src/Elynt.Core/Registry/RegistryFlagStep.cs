using System.Globalization;
using System.Text;
using Elynt.Core.Journal;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Registry;

/// <summary>
/// A tweak step that switches one bit of a REG_SZ that holds a decimal number of bit flags (as the accessibility
/// settings keep theirs, e.g. Sticky Keys' "510"), leaving the other bits as they are. A value that is missing or isn't
/// a number counts as <see cref="WindowsDefault"/>, the flags Windows uses when there is none.
/// </summary>
/// <param name="Flag">The bit, e.g. 4 for a shortcut's "hotkey active".</param>
/// <param name="On">Whether the step sets the bit or clears it.</param>
/// <param name="WindowsDefault">The flags Windows uses when the value is missing.</param>
public sealed record RegistryFlagStep(RegistryLocation Location, uint Flag, bool On, uint WindowsDefault) : TweakStep
{
    public override ChangeTarget Target => new RegistryTarget(Location, RegistryValue.String($"{(On ? "set" : "clear")} bit {Flag}"));

    public override string DescribeChange() =>
        $"{(On ? "Set" : "Clear")} bit {Flag} of the number in {Location} (REG_SZ), keeping its other bits";

    public override bool IsApplied(SystemAdapters system) =>
        RegistryFlags.IsSet(RegistryFlags.Read(system.Registry.GetValue(Location), WindowsDefault), Flag) == On;

    public override StepRecord Capture(SystemAdapters system)
    {
        var before = system.Registry.GetValue(Location);
        var flags = RegistryFlags.Read(before, WindowsDefault);
        return new RegistryFlagRecord(
            Location, Flag, WindowsDefault, before, RegistryFlags.Write(RegistryFlags.With(flags, Flag, On)),
            RegistryFlags.IsSet(flags, Flag), RegistryValueStep.MissingKeys(system.Registry, Location));
    }

    public override void Apply(SystemAdapters system)
    {
        var flags = RegistryFlags.Read(system.Registry.GetValue(Location), WindowsDefault);
        system.Registry.SetValue(Location, RegistryFlags.Write(RegistryFlags.With(flags, Flag, On)));
    }
}

/// <summary>The exact prior state of a flags value, plus whether the one bit the app changed was set.</summary>
/// <param name="Before">The whole value as it was, or null when it did not exist.</param>
/// <param name="After">The whole value the app wrote.</param>
public sealed record RegistryFlagRecord(
    RegistryLocation Location,
    uint Flag,
    uint WindowsDefault,
    RegistryValue? Before,
    RegistryValue After,
    bool FlagWasOn,
    IReadOnlyList<string> CreatedKeys) : StepRecord
{
    /// <summary>HKLM is the PC's; HKCU is the account's own.</summary>
    public override bool AffectsEveryAccount() => Location.IsMachineWide;

    /// <summary>
    /// Only the app's own bit counts: other bits (usually changed in Settings, such as Sticky Keys itself) are kept on
    /// undo, so changing them is not a conflict. A bit can only be on or off, so whichever it is now is one the app
    /// knows how to put back.
    /// </summary>
    public override string? FindConflict(SystemAdapters system) => null;

    public override void Undo(SystemAdapters system)
    {
        var current = system.Registry.GetValue(Location);
        if (After.Equals(current))
        {
            // Nothing else touched it since: put back the exact bytes, or delete a value that didn't exist.
            if (Before is null)
                system.Registry.DeleteValue(Location);
            else
                system.Registry.SetValue(Location, Before);
            foreach (var key in CreatedKeys)
                system.Registry.DeleteKeyIfEmpty(Location.Root, key);
            return;
        }

        // Something else changed other bits since. Keep those; put back only the app's bit.
        var flags = RegistryFlags.Read(current, WindowsDefault);
        system.Registry.SetValue(Location, RegistryFlags.Write(RegistryFlags.With(flags, Flag, FlagWasOn)));
    }
}

/// <summary>Reading and writing a decimal number of bit flags kept as a REG_SZ.</summary>
internal static class RegistryFlags
{
    /// <summary>The flags in the value, or <paramref name="fallback"/> when it is missing, not a string or not a number.</summary>
    public static uint Read(RegistryValue? value, uint fallback)
    {
        if (value is not { Kind: RegistryValueKind.String or RegistryValueKind.ExpandString })
            return fallback;
        var text = Encoding.Unicode.GetString(value.Data).Split('\0')[0].Trim();
        return uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var flags) ? flags : fallback;
    }

    public static RegistryValue Write(uint flags) => RegistryValue.String(flags.ToString(CultureInfo.InvariantCulture));

    public static bool IsSet(uint flags, uint flag) => (flags & flag) == flag;

    public static uint With(uint flags, uint flag, bool on) => on ? flags | flag : flags & ~flag;
}
