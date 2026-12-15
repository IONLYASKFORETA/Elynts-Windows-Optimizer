using System.Text.RegularExpressions;

namespace Elynt.Core.Tweaks;

/// <summary>
/// Hardware traits recognised from what Windows reports: CPU, GPU and PC model names, installed memory, and each
/// monitor's EDID.
/// </summary>
public static partial class HardwareNames
{
    /// <summary>
    /// <see cref="HardwareTraits.Handheld"/> for the handheld gaming PCs known by their firmware's model names (ROG
    /// Ally, Legion Go, Steam Deck, MSI Claw, AYANEO, OneXPlayer, GPD). A handheld not on the list reads as a laptop.
    /// </summary>
    public static HardwareTraits FromSystemModel(string manufacturer, string family, string product)
    {
        var model = $"{family} {product}";
        var handheld =
            HandheldModel().IsMatch(model) ||
            (manufacturer.StartsWith("Valve", StringComparison.OrdinalIgnoreCase) && ValveHandheld().IsMatch(product)) ||
            (manufacturer.StartsWith("Micro-Star", StringComparison.OrdinalIgnoreCase) && MsiClaw().IsMatch(model)) ||
            HandheldMaker().IsMatch(manufacturer);
        return handheld ? HardwareTraits.Handheld : HardwareTraits.None;
    }

    /// <summary>The most memory, in MB, that still counts as <see cref="HardwareTraits.LowMemory"/>: 16 GB.</summary>
    public const long LowMemoryMb = 16 * 1024;

    /// <summary><see cref="HardwareTraits.LowMemory"/> for 16 GB or less; nothing when the size is unknown (0).</summary>
    public static HardwareTraits FromInstalledMemory(long megabytes) =>
        megabytes is > 0 and <= LowMemoryMb ? HardwareTraits.LowMemory : HardwareTraits.None;

    /// <summary>
    /// <see cref="HardwareTraits.VrrDisplay"/> and <see cref="HardwareTraits.HdrDisplay"/> from one monitor's EDID: AMD's
    /// FreeSync block, the HDMI Forum block with a VRR range, or DisplayID's Adaptive-Sync block mean variable refresh
    /// rate; an HDR static metadata block that lists PQ (SMPTE ST 2084) means HDR. A short or broken EDID gives what
    /// could be read. A DisplayPort monitor that only says so to the graphics card (not in its EDID) isn't found.
    /// </summary>
    public static HardwareTraits FromEdid(ReadOnlySpan<byte> edid)
    {
        const int BlockSize = 128;
        var traits = HardwareTraits.None;
        if (edid.Length < BlockSize)
            return traits;
        var extensions = edid[126];
        for (var i = 1; i <= extensions && (i + 1) * BlockSize <= edid.Length; i++)
        {
            var extension = edid.Slice(i * BlockSize, BlockSize);
            traits |= extension[0] switch
            {
                0x02 => FromCtaDataBlocks(extension[4..Math.Clamp((int)extension[2], 4, BlockSize)]),
                0x70 => FromDisplayId(extension),
                _ => HardwareTraits.None,
            };
        }
        return traits;
    }

    /// <summary>A CTA-861 data block collection: each block's tag code and length in its first byte, then its payload.</summary>
    private static HardwareTraits FromCtaDataBlocks(ReadOnlySpan<byte> blocks)
    {
        var traits = HardwareTraits.None;
        for (var at = 0; at < blocks.Length;)
        {
            var tag = blocks[at] >> 5;
            var length = blocks[at] & 0x1F;
            if (at + 1 + length > blocks.Length)
                break;
            var payload = blocks.Slice(at + 1, length);
            if (tag == 3 && length >= 3)
            {
                // Vendor-specific: the IEEE OUI, least significant byte first.
                var oui = payload[0] | payload[1] << 8 | payload[2] << 16;
                if (oui == 0x00001A)
                    traits |= HardwareTraits.VrrDisplay; // AMD FreeSync
                else if (oui == 0xC45DD8 && length >= 9 && (payload[8] & 0x3F) > 0)
                    traits |= HardwareTraits.VrrDisplay; // HDMI Forum, with a VRRmin: HDMI VRR
            }
            else if (tag == 7 && length >= 2 && payload[0] == 0x06 && (payload[1] & 0b100) != 0)
            {
                traits |= HardwareTraits.HdrDisplay; // HDR static metadata listing SMPTE ST 2084 (PQ)
            }
            at += 1 + length;
        }
        return traits;
    }

    /// <summary>A DisplayID section: a 5-byte header, then blocks of a tag, a revision, a payload length and the payload.</summary>
    private static HardwareTraits FromDisplayId(ReadOnlySpan<byte> extension)
    {
        var traits = HardwareTraits.None;
        var end = Math.Min(extension.Length - 1, 5 + extension[2]);
        for (var at = 5; at + 3 <= end;)
        {
            var tag = extension[at];
            var length = extension[at + 2];
            if (at + 3 + length > end)
                break;
            if (tag == 0x2B)
                traits |= HardwareTraits.VrrDisplay; // DisplayID 2.0 Adaptive-Sync
            else if (tag == 0x81)
                traits |= FromCtaDataBlocks(extension.Slice(at + 3, length)); // CTA blocks carried inside DisplayID
            at += 3 + length;
        }
        return traits;
    }

    [GeneratedRegex(@"\bROG (Xbox )?Ally\b|\bRC7[123][A-Z]*\b|\bLegion Go\b|\bONEXPLAYER\b", RegexOptions.IgnoreCase)]
    private static partial Regex HandheldModel();

    // Valve's Steam Deck boards: Jupiter (LCD) and Galileo (OLED).
    [GeneratedRegex(@"^(Jupiter|Galileo)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ValveHandheld();

    [GeneratedRegex(@"\bClaw\b", RegexOptions.IgnoreCase)]
    private static partial Regex MsiClaw();

    // Makers that only make handheld gaming PCs.
    [GeneratedRegex(@"^(AYANEO|AYADEVICE|ONE-NETBOOK|GPD)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HandheldMaker();

    /// <summary>
    /// <see cref="HardwareTraits.DualCcdX3dCpu"/> for the Ryzen X3D parts with two CCDs, and
    /// <see cref="HardwareTraits.CoreUltraCpu"/> for Intel's Core Ultra processors.
    /// </summary>
    public static HardwareTraits FromCpuName(string cpuName) =>
        (DualCcdX3d().IsMatch(cpuName) ? HardwareTraits.DualCcdX3dCpu : HardwareTraits.None) |
        (CoreUltra().IsMatch(cpuName) ? HardwareTraits.CoreUltraCpu : HardwareTraits.None);

    /// <summary><see cref="HardwareTraits.FrameGenerationGpu"/> for NVIDIA GeForce RTX 40 and 50 series cards.</summary>
    public static HardwareTraits FromGpuName(string gpuName) =>
        FrameGeneration().IsMatch(gpuName) ? HardwareTraits.FrameGenerationGpu : HardwareTraits.None;

    // 7900X3D, 7950X3D, 9900X3D, 9950X3D. The 5800X3D, 7800X3D and 9800X3D have one CCD.
    [GeneratedRegex(@"\b[79]9[05]0X3D\b", RegexOptions.IgnoreCase)]
    private static partial Regex DualCcdX3d();

    // "Intel(R) Core(TM) Ultra 7 155H". Intel's Core 3, 5 and 7 without "Ultra" have older graphics.
    [GeneratedRegex(@"\bCore(\(TM\))?\s+Ultra\b", RegexOptions.IgnoreCase)]
    private static partial Regex CoreUltra();

    [GeneratedRegex(@"\bRTX\s*[45]0\d0\b", RegexOptions.IgnoreCase)]
    private static partial Regex FrameGeneration();
}
