using Elynt.Core.Checks;

namespace Elynt.Core.Tests.Checks;

/// <summary>Windows' System log, holding the Kernel-Processor-Power event 37s the test logs.</summary>
public sealed class FakeCpuSpeedLimits : ICpuSpeedLimits
{
    /// <summary>When each event 37 was logged.</summary>
    public List<DateTimeOffset> Logged { get; } = [];

    /// <summary>Reading the log fails with this.</summary>
    public Exception? Fail { get; set; }

    public int FirmwareLimitsBetween(DateTimeOffset from, DateTimeOffset to) =>
        Fail is null ? Logged.Count(at => at >= from && at <= to) : throw Fail;
}
