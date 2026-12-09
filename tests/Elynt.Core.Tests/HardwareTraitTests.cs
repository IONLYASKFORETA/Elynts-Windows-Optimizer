using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests;

/// <summary>Hardware the gaming warnings depend on, recognised from the names Windows reports.</summary>
public class HardwareTraitTests
{
    [Theory]
    [InlineData("AMD Ryzen 9 7950X3D 16-Core Processor")]
    [InlineData("AMD Ryzen 9 7900X3D 12-Core Processor")]
    [InlineData("AMD Ryzen 9 9950X3D 16-Core Processor")]
    [InlineData("AMD Ryzen 9 9900X3D 12-Core Processor")]
    public void Dual_CCD_X3D_CPUs_are_recognised(string cpu) =>
        Assert.Equal(HardwareTraits.DualCcdX3dCpu, HardwareNames.FromCpuName(cpu));

    [Theory]
    [InlineData("AMD Ryzen 7 7800X3D 8-Core Processor")]
    [InlineData("AMD Ryzen 7 9800X3D 8-Core Processor")]
    [InlineData("AMD Ryzen 7 5800X3D 8-Core Processor")]
    [InlineData("AMD Ryzen 9 7950X 16-Core Processor")]
    [InlineData("13th Gen Intel(R) Core(TM) i7-13700K")]
    [InlineData("Intel(R) Core(TM) 7 150U")]
    [InlineData("")]
    public void Single_CCD_and_other_CPUs_are_not(string cpu) =>
        Assert.Equal(HardwareTraits.None, HardwareNames.FromCpuName(cpu));

    [Theory]
    [InlineData("Intel(R) Core(TM) Ultra 7 155H")]
    [InlineData("Intel(R) Core(TM) Ultra 7 258V")]
    [InlineData("Intel(R) Core(TM) Ultra 9 285H")]
    public void Core_Ultra_CPUs_are_recognised(string cpu) =>
        Assert.Equal(HardwareTraits.CoreUltraCpu, HardwareNames.FromCpuName(cpu));

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4090")]
    [InlineData("NVIDIA GeForce RTX 4070 Ti SUPER")]
    [InlineData("NVIDIA GeForce RTX 4060 Laptop GPU")]
    [InlineData("NVIDIA GeForce RTX 5070")]
    public void RTX_40_and_50_cards_can_use_Frame_Generation(string gpu) =>
        Assert.Equal(HardwareTraits.FrameGenerationGpu, HardwareNames.FromGpuName(gpu));

    [Theory]
    [InlineData("NVIDIA GeForce RTX 3080")]
    [InlineData("NVIDIA GeForce GTX 1080 Ti")]
    [InlineData("AMD Radeon RX 7900 XTX")]
    [InlineData("Intel(R) Arc(TM) A770 Graphics")]
    public void Older_and_other_cards_cannot(string gpu) =>
        Assert.Equal(HardwareTraits.None, HardwareNames.FromGpuName(gpu));

    [Theory]
    [InlineData("ASUSTeK COMPUTER INC.", "ROG Ally", "ROG Ally RC71L_RC71L")]
    [InlineData("ASUSTeK COMPUTER INC.", "ROG Ally X", "ROG Ally X RC72LA_RC72LA")]
    [InlineData("ASUSTeK COMPUTER INC.", "ROG Xbox Ally", "ROG Xbox Ally X RC73XA")]
    [InlineData("LENOVO", "Legion Go 8APU1", "83E1")]
    [InlineData("LENOVO", "Legion Go S 8ARP1", "83L3")]
    [InlineData("Valve", "Aerith", "Jupiter")]
    [InlineData("Valve", "Sephiroth", "Galileo")]
    [InlineData("Micro-Star International Co., Ltd.", "Claw", "Claw A1M")]
    [InlineData("AYANEO", "AYANEO 2S", "AYANEO 2S")]
    [InlineData("ONE-NETBOOK", "ONEXPLAYER X1", "ONEXPLAYER X1 i")]
    public void Handheld_gaming_PCs_are_recognised_from_their_model(string manufacturer, string family, string product) =>
        Assert.Equal(HardwareTraits.Handheld, HardwareNames.FromSystemModel(manufacturer, family, product));

    [Theory]
    [InlineData("ASUSTeK COMPUTER INC.", "ROG Strix", "ROG Strix G614JV_G614JV")]
    [InlineData("LENOVO", "Legion Pro 7 16IRX9H", "83DE")]
    [InlineData("Micro-Star International Co., Ltd.", "MS-7D75", "MS-7D75")]
    [InlineData("To Be Filled By O.E.M.", "", "")]
    public void Laptops_and_desktops_are_not_handhelds(string manufacturer, string family, string product) =>
        Assert.Equal(HardwareTraits.None, HardwareNames.FromSystemModel(manufacturer, family, product));

    [Theory]
    [InlineData(8 * 1024, HardwareTraits.LowMemory)]
    [InlineData(16 * 1024, HardwareTraits.LowMemory)]
    [InlineData(24 * 1024, HardwareTraits.None)]
    [InlineData(32 * 1024, HardwareTraits.None)]
    [InlineData(0, HardwareTraits.None)] // unknown: no advice on a guess
    public void Sixteen_GB_of_memory_or_less_is_little_memory(long megabytes, HardwareTraits expected) =>
        Assert.Equal(expected, HardwareNames.FromInstalledMemory(megabytes));

    [Fact]
    public void A_monitor_with_AMD_FreeSync_can_do_variable_refresh_rate() =>
        Assert.Equal(HardwareTraits.VrrDisplay, HardwareNames.FromEdid(Edid(Cta(Block(3, 0x1A, 0x00, 0x00, 0x02, 0x01, 48, 165)))));

    [Fact]
    public void A_monitor_with_HDMI_variable_refresh_rate_can_do_it()
    {
        // HDMI Forum block: version 1, TMDS rate, two flag bytes, FRL, features, then VRRmin 48 and VRRmax 144.
        var block = Block(3, 0xD8, 0x5D, 0xC4, 0x01, 0x78, 0x80, 0x00, 0x00, 48, 144);

        Assert.Equal(HardwareTraits.VrrDisplay, HardwareNames.FromEdid(Edid(Cta(block))));
    }

    [Fact]
    public void An_HDMI_2_1_monitor_without_variable_refresh_rate_cant() =>
        Assert.Equal(HardwareTraits.None, HardwareNames.FromEdid(Edid(Cta(Block(3, 0xD8, 0x5D, 0xC4, 0x01, 0x78, 0x80, 0x00, 0x00, 0, 0)))));

    [Fact]
    public void A_DisplayID_Adaptive_Sync_block_means_variable_refresh_rate() =>
        Assert.Equal(HardwareTraits.VrrDisplay, HardwareNames.FromEdid(Edid(DisplayId(0x2B, 0x00, 0x06, 0x00, 0x00, 48, 0x8F, 0x00, 0x00))));

    [Fact]
    public void A_monitor_that_can_show_PQ_HDR_is_an_HDR_display()
    {
        // HDR static metadata: extended tag 6, EOTFs SDR and SMPTE ST 2084, static metadata type 1.
        var hdr = Block(7, 0x06, 0b0000_0101, 0x01);

        Assert.Equal(HardwareTraits.HdrDisplay, HardwareNames.FromEdid(Edid(Cta(hdr))));
    }

    [Fact]
    public void HDR_and_FreeSync_inside_a_DisplayID_CTA_block_both_count()
    {
        byte[] cta = [.. Block(7, 0x06, 0b0000_0101, 0x01), .. Block(3, 0x1A, 0x00, 0x00, 0x02, 0x01, 48, 165)];

        Assert.Equal(HardwareTraits.HdrDisplay | HardwareTraits.VrrDisplay, HardwareNames.FromEdid(Edid(DisplayId(0x81, 0x00, (byte)cta.Length, cta))));
    }

    [Fact]
    public void A_plain_monitor_or_a_broken_EDID_has_neither()
    {
        Assert.Equal(HardwareTraits.None, HardwareNames.FromEdid(Edid()));
        Assert.Equal(HardwareTraits.None, HardwareNames.FromEdid(Edid(Cta(Block(7, 0x06, 0b0000_0001, 0x01)))));
        Assert.Equal(HardwareTraits.None, HardwareNames.FromEdid([]));
        // Says it has an extension, then stops short.
        Assert.Equal(HardwareTraits.None, HardwareNames.FromEdid(Edid(Cta(Block(3, 0x1A, 0x00, 0x00)))[..140]));
    }

    // ---- EDID building blocks (VESA E-EDID 1.4, CTA-861, DisplayID) ----

    /// <summary>A 128-byte base block followed by the given 128-byte extensions.</summary>
    private static byte[] Edid(params byte[][] extensions)
    {
        var edid = new byte[128 * (1 + extensions.Length)];
        byte[] header = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];
        header.CopyTo(edid, 0);
        edid[18] = 1;
        edid[19] = 4;
        edid[126] = (byte)extensions.Length;
        for (var i = 0; i < extensions.Length; i++)
            extensions[i].CopyTo(edid, 128 * (i + 1));
        return edid;
    }

    /// <summary>A CTA-861 extension holding the given data blocks.</summary>
    private static byte[] Cta(params byte[] dataBlocks)
    {
        var extension = new byte[128];
        extension[0] = 0x02;
        extension[1] = 0x03;
        extension[2] = (byte)(4 + dataBlocks.Length);
        dataBlocks.CopyTo(extension, 4);
        return extension;
    }

    /// <summary>A CTA data block: its tag code and length in the first byte, then the payload.</summary>
    private static byte[] Block(int tag, params byte[] payload) => [(byte)(tag << 5 | payload.Length), .. payload];

    /// <summary>A DisplayID extension holding one data block: its tag, revision, payload length and payload.</summary>
    private static byte[] DisplayId(byte tag, byte revision, byte length, params byte[] payload)
    {
        var extension = new byte[128];
        extension[0] = 0x70;
        extension[1] = 0x20;
        extension[2] = (byte)(3 + payload.Length);
        extension[3] = 0x00;
        extension[4] = 0x00;
        byte[] block = [tag, revision, length, .. payload];
        block.CopyTo(extension, 5);
        return extension;
    }
}
