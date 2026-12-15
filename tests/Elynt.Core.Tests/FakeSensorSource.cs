using Elynt.Core.Sensors;

namespace Elynt.Core.Tests;

/// <summary>A sensor source whose values the test sets, and changes as a game goes on.</summary>
public sealed class FakeSensorSource(string name, params SensorReading[] readings) : ISensorSource
{
    public string Name => name;

    public Exception? Fail { get; set; }

    /// <summary>What every read gives from now on.</summary>
    public SensorReading[] Readings { get; set; } = readings;

    public IReadOnlyList<SensorReading> Read() => Fail is null ? Readings : throw Fail;
}
