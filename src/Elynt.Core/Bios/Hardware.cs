namespace Elynt.Core.Bios;

/// <summary>What a BIOS readout found. NotApplicable means the setting doesn't exist on this hardware.</summary>
public enum ReadoutState
{
    Unknown,
    On,
    Off,
    NotApplicable,
}

public enum MemoryType
{
    Other,
    Ddr4,
    Ddr5,
}

/// <summary>One installed memory module, with speeds in MT/s (the "DDR5-6000" number).</summary>
/// <param name="RatedMts">The module's own SMBIOS speed: the JEDEC rating firmware reports, not the XMP/EXPO speed.</param>
/// <param name="ConfiguredMts">The speed the BIOS is running it at right now.</param>
public sealed record MemoryModule(MemoryType Type, int RatedMts, int ConfiguredMts)
{
    /// <summary>The module's size in MB, or 0 when firmware doesn't say.</summary>
    public int SizeMb { get; init; }

    /// <summary>The slot's name as the board maker wrote it (SMBIOS Device Locator), e.g. "DIMM_A2", or "" when firmware gives none.</summary>
    public string DeviceLocator { get; init; } = "";

    /// <summary>The slot's bank or channel name (SMBIOS Bank Locator), e.g. "P0 CHANNEL A", or "" when firmware gives none.</summary>
    public string BankLocator { get; init; } = "";
}

/// <summary>Read-only facts about the PC's board, CPU and memory, as firmware reports them.</summary>
/// <param name="Pbo">Whether AMD Precision Boost Overdrive is on, if the adapter can tell.</param>
public sealed record HardwareSnapshot(
    string BoardManufacturer,
    string BoardProduct,
    string CpuName,
    IReadOnlyList<MemoryModule> Memory,
    ReadoutState Pbo)
{
    /// <summary>The board's maker and model in one, or empty when firmware gives neither.</summary>
    public string BoardName => $"{BoardManufacturer} {BoardProduct}".Trim();
}

/// <summary>Reads the hardware facts the BIOS readouts and guides are built from. It never changes anything.</summary>
public interface IHardwareInfo
{
    HardwareSnapshot Read();
}
