using Elynt.Core.Checks;
using Elynt.Core.Power;

namespace Elynt.Core.Tests.Checks;

/// <summary>Where the PC's power comes from and how hard Windows saves it, as the test sets it while a game runs.</summary>
public sealed class FakePowerState : IPowerState
{
    /// <summary>What every read gives from now on: plugged in, on the Balanced plan's middle mode, until set.</summary>
    public PowerReading Now { get; set; } = new(OnBattery: false, BatterySaver: false, Mode: PowerModes.Balanced);

    public PowerReading Read() => Now;
}
