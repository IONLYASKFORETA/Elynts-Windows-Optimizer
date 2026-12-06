using Elynt.Core.Profiles;

namespace Elynt.Core.Tests.Profiles;

/// <summary>Processes starting and exiting when the test says so. The sample PC plays its games through it too.</summary>
public sealed class FakeProcessEvents : IProcessEvents
{
    public event EventHandler<ProcessStarted>? Started;

    public event EventHandler<int>? Exited;

    public void Start(int pid, string exePath, string user) => Started?.Invoke(this, new ProcessStarted(pid, exePath, user));

    public void Exit(int pid) => Exited?.Invoke(this, pid);
}
