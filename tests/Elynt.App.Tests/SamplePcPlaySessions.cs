[assembly: AssemblyFixture(typeof(Elynt.App.Tests.SamplePcPlaySessions))]

namespace Elynt.App.Tests;

/// <summary>
/// Records the sample PC's play sessions once, before any test starts. Several page tests build a sample PC in their
/// constructor, inside their 10 s timeout, and on a small CI machine the first ones spent most of it recording.
/// </summary>
public sealed class SamplePcPlaySessions
{
    public SamplePcPlaySessions() => Elynt.Core.Tests.SamplePc.RecordPlaySessions();
}
