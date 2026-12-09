[assembly: AssemblyFixture(typeof(Elynt.Core.Tests.SamplePcPlaySessions))]

namespace Elynt.Core.Tests;

/// <summary>
/// Builds the sample PC once before any test starts: its play sessions and the tests it has run. A test that built it
/// first would otherwise hold every other test that needs it, and the threads they block leave the pipe tests' own
/// connections waiting past their timeouts.
/// </summary>
public sealed class SamplePcPlaySessions
{
    public SamplePcPlaySessions() => SamplePc.RecordPlaySessions();
}
