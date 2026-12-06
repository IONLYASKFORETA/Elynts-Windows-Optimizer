using Elynt.Core.Bios;
using Elynt.Core.Overview;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Logging;

namespace Elynt.Core;

/// <summary>The PC overview: the Home page's figures in one query.</summary>
public partial interface IEngine
{
    /// <summary>
    /// The Home page's figures: the board, CPU, GPUs, memory and Windows, the tweaks that are on out of those that fit
    /// this PC, pending reboots, and each section's on and total counts. Tweaks that don't fit this PC are left out.
    /// The hardware is read once per connection, and the tweaks are counted again only after a change.
    /// </summary>
    PcOverview GetPcOverview();
}

public sealed partial class Engine
{
    // Home asks for the overview every time it is shown. The parts don't change while a window is connected (the
    // service builds one Engine per connection), and every change the app makes goes through the journal every
    // connection shares, so the counts only need redoing once the journal has moved.
    private (PcHardware Hardware, WindowsRelease Windows)? _pc;
    private TweakTally? _tally;

    public PcOverview GetPcOverview()
    {
        var (hardware, windows) = _pc ?? ReadPc();
        var tally = _tally is { } counted && counted.JournalVersion == journal.Version ? counted : CountTweaks();
        return new PcOverview(hardware, windows, tally.On, tally.Total, tally.PendingReboots, tally.Sections);
    }

    /// <summary>Counts every tweak's live state, noting the journal's version first so a change made meanwhile counts again.</summary>
    private TweakTally CountTweaks()
    {
        var version = journal.Version;
        var tweaks = ListTweaks();
        // Counted as a section's own header counts them, so Home and the section always agree.
        var all = TweakCount.Of(tweaks);
        var tally = new TweakTally(
            version,
            all.On,
            all.Total,
            tweaks.Count(t => t.PendingReboot),
            Sections.All.Select(section =>
            {
                var count = TweakCount.Of(tweaks.Where(t => t.Section == section));
                return new SectionCount(section, count.On, count.Total);
            }).ToList());
        _tally = tally;
        return tally;
    }

    /// <summary>
    /// The board, CPU and memory from the firmware, the GPUs from the driver inventory, and Windows. Kept once every
    /// part was read without an error, so a failed read is tried again next time. Never throws.
    /// </summary>
    private (PcHardware, WindowsRelease) ReadPc()
    {
        var complete = true;
        HardwareSnapshot? snapshot = null;
        try
        {
            snapshot = system.Hardware?.Read();
        }
        catch (Exception ex)
        {
            complete = false;
            _log.LogWarning(ex, "Couldn't read the board, CPU and memory details");
        }

        IReadOnlyList<string> gpus = [];
        try
        {
            gpus = system.Drivers?.Inventory.DisplayAdapters().Select(adapter => adapter.Name).ToList() ?? [];
        }
        catch (Exception ex)
        {
            complete = false;
            _log.LogWarning(ex, "Couldn't read the display adapters");
        }

        var board = snapshot?.BoardName ?? "";
        var memoryMb = snapshot?.Memory.Sum(module => module.SizeMb) ?? 0;
        var pc = (new PcHardware(
            board.Length > 0 ? board : null,
            string.IsNullOrWhiteSpace(snapshot?.CpuName) ? null : snapshot.CpuName,
            gpus,
            memoryMb > 0 ? memoryMb : null), WindowsRelease.Of(system.System));
        if (complete)
            _pc = pc;
        return pc;
    }

    /// <summary>The overview's counts, and the journal version they were counted at.</summary>
    private sealed record TweakTally(long JournalVersion, int On, int Total, int PendingReboots, IReadOnlyList<SectionCount> Sections);
}
