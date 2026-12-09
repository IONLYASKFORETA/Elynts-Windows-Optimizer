using System.Text.RegularExpressions;
using Elynt.Core.Bios;

namespace Elynt.Core.Checks;

/// <summary>
/// Memory sticks in words, and which channel a stick's slot is on, read from the slot names the board maker wrote in
/// SMBIOS. Makers write them differently, so a channel is named only when the names say it plainly.
/// </summary>
internal static partial class MemoryChannels
{
    /// <summary>
    /// The channel a stick's slot names say it is on, e.g. "channel A", or "channel A of controller 1" where the board
    /// names a memory controller too (DDR5 on Intel puts each stick on its own controller, each with its own channel A).
    /// Null when the names don't say.
    /// </summary>
    public static string? Of(MemoryModule stick)
    {
        var names = $"{stick.DeviceLocator} {stick.BankLocator}".ToUpperInvariant();
        var channel = ChannelWord().Match(names) is { Success: true } word ? word.Groups[1].Value
            : LetteredSlot().Match(names) is { Success: true } slot ? slot.Groups[1].Value
            : names.Split([' ', '_', '-'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(token => SlotToken().IsMatch(token))?[..1];
        if (channel is null)
            return null;
        return Controller().Match(names) is { Success: true } controller
            ? $"channel {channel} of controller {controller.Groups[1].Value}"
            : $"channel {channel}";
    }

    /// <summary>"CHANNEL A", "ChannelB-DIMM0", "P0_Node0_Channel1_Dimm0".</summary>
    [GeneratedRegex(@"CHANNEL\s*[-_]?\s*([A-H]|\d+)(?![A-Z0-9])")]
    private static partial Regex ChannelWord();

    /// <summary>A slot named by its channel letter and position: "DIMM_A2", "DIMMB1", "DDR4_A1".</summary>
    [GeneratedRegex(@"(?<![A-Z])(?:SO)?(?:DIMM|DDR\d?)\s*[-_]?\s*([A-H])\d")]
    private static partial Regex LetteredSlot();

    /// <summary>A name that is the channel letter and position alone: "A1", "B2".</summary>
    [GeneratedRegex(@"^[A-H]\d$")]
    private static partial Regex SlotToken();

    [GeneratedRegex(@"CONTROLLER\s*[-_]?\s*(\d+)")]
    private static partial Regex Controller();

    /// <summary>One stick in words: "16 GB DDR5 in DIMM_A2 (BANK 0)".</summary>
    public static string Describe(MemoryModule stick)
    {
        var type = stick.Type switch
        {
            MemoryType.Ddr4 => " DDR4",
            MemoryType.Ddr5 => " DDR5",
            _ => "",
        };
        var size = stick.SizeMb > 0 ? Size(stick.SizeMb) : "a stick of unknown size";
        var slot = SlotName(stick);
        return slot.Length == 0 ? $"{size}{type}" : $"{size}{type} in {slot}";
    }

    /// <summary>A stick's slot names as the firmware gives them: "DIMM_A2 (BANK 0)", or "" when it gives none.</summary>
    public static string SlotName(MemoryModule stick) => (stick.DeviceLocator, stick.BankLocator) switch
    {
        ("", "") => "",
        (var slot, "") => slot,
        ("", var bank) => bank,
        var (slot, bank) => $"{slot} ({bank})",
    };

    /// <summary>A size in MB as people say it: "16 GB", or "512 MB" below a whole GB.</summary>
    public static string Size(int megabytes) => megabytes % 1024 == 0 ? $"{megabytes / 1024} GB" : $"{megabytes} MB";
}
