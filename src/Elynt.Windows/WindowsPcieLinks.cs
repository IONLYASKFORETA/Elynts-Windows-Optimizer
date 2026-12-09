using System.Runtime.InteropServices;
using Elynt.Core.Checks;

namespace Elynt.Windows;

/// <summary>
/// The PCIe links Windows records for a graphics card (DEVPKEY_PciDevice_MaxLinkSpeed and MaxLinkWidth, read with
/// CM_Get_DevNode_Property): the most the card supports, and the most the slot above it supports. The live link
/// (CurrentLinkSpeed) is never read here: cards slow it down while idle. Some cards hold a PCIe switch of their own
/// (Intel Arc, AMD Radeon RX 5000 and newer), so the GPU reports only its link inside the card; the card's link is
/// the one at the top of that switch, the highest bridge above the GPU that carries the GPU's own vendor id.
/// Not yet verified on a real PC; Windows' headers name link speeds only up to 5 GT/s, and higher generations are
/// read as the PCIe register's codes 3, 4 and 5.
/// </summary>
public static partial class WindowsPcieLinks
{
    private const int CrSuccess = 0;
    private const uint DevpropTypeUint32 = 7;
    private const uint UpstreamSwitchPort = 9; // DevProp_PciDevice_BridgeType_PciExpressUpstreamSwitchPort
    private const uint DownstreamSwitchPort = 10; // DevProp_PciDevice_BridgeType_PciExpressDownstreamSwitchPort

    // DEVPKEY_PciDevice_* (pciprop.h).
    private static readonly Guid PciDevice = new("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62");
    private const uint DeviceTypePid = 1;
    private const uint MaxLinkSpeedPid = 11;
    private const uint MaxLinkWidthPid = 12;

    /// <summary>
    /// The card's best link and the best it reaches with its slot, for the GPU with this Plug and Play instance id
    /// (e.g. "PCI\VEN_1002&amp;DEV_747E&amp;…\…"). Either is null when Windows doesn't record it.
    /// </summary>
    public static (PcieLink? Card, PcieLink? WithSlot) Read(string instanceId)
    {
        if (!OperatingSystem.IsWindows() || CM_Locate_DevNode(out var node, instanceId, 0) != CrSuccess)
            return (null, null);

        var vendor = VendorOf(instanceId);
        var top = node;
        uint slot;
        // Up through the card's own switch, if it has one, to the port it plugs into.
        while (true)
        {
            if (CM_Get_Parent(out slot, top, 0) != CrSuccess)
                return (Link(top), null);
            if (vendor is null || VendorOf(DeviceId(slot)) != vendor || Uint(slot, DeviceTypePid) is not (UpstreamSwitchPort or DownstreamSwitchPort))
                break;
            top = slot;
        }

        var card = Link(top);
        var port = Link(slot);
        if (card is null || port is null)
            return (card, null);
        int? lanes = card.Lanes is { } cardLanes && port.Lanes is { } portLanes ? Math.Min(cardLanes, portLanes) : null;
        return (card, new PcieLink(Math.Min(card.Generation, port.Generation), lanes));
    }

    /// <summary>A device's best link as Windows records it, or null when it records none (not a PCIe device).</summary>
    private static PcieLink? Link(uint node) =>
        Uint(node, MaxLinkSpeedPid) is { } speed and > 0 ? new PcieLink((int)speed, Uint(node, MaxLinkWidthPid) is { } width and > 0 ? (int)width : null) : null;

    /// <summary>"1002" from "PCI\VEN_1002&amp;DEV_…", or null for a device that isn't on PCI.</summary>
    private static string? VendorOf(string? instanceId) =>
        instanceId is not null && instanceId.StartsWith(@"PCI\VEN_", StringComparison.OrdinalIgnoreCase) && instanceId.Length >= 12
            ? instanceId[8..12].ToUpperInvariant()
            : null;

    private static unsafe string? DeviceId(uint node)
    {
        var buffer = stackalloc char[200]; // MAX_DEVICE_ID_LEN
        return CM_Get_Device_ID(node, buffer, 200, 0) == CrSuccess ? new string(buffer) : null;
    }

    private static unsafe uint? Uint(uint node, uint pid)
    {
        var key = new DevPropKey { Fmtid = PciDevice, Pid = pid };
        uint value;
        var size = (uint)sizeof(uint);
        return CM_Get_DevNode_Property(node, &key, out var type, (byte*)&value, ref size, 0) == CrSuccess && type == DevpropTypeUint32
            ? value
            : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid Fmtid;
        public uint Pid;
    }

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CM_Locate_DevNode(out uint devInst, string deviceId, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Parent")]
    private static partial int CM_Get_Parent(out uint parent, uint devInst, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_IDW")]
    private static unsafe partial int CM_Get_Device_ID(uint devInst, char* buffer, uint bufferLength, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW")]
    private static unsafe partial int CM_Get_DevNode_Property(uint devInst, DevPropKey* key, out uint propertyType, byte* buffer, ref uint bufferSize, uint flags);
}
