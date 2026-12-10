using Elynt.App.ViewModels;
using Elynt.Core.Setup;

namespace Elynt.App.Tests;

/// <summary>
/// The background service's setup, scripted: what checking it finds, and whether the user says Yes when Windows asks
/// for permission to set it up. The screenshot tour uses it too, to show the first run without a UAC prompt.
/// </summary>
public sealed class FakeServiceSetup(ServiceSetupState state) : IServiceSetup
{
    /// <summary>What checking the service finds now.</summary>
    public ServiceSetupState State { get; set; } = state;

    /// <summary>Whether the user says Yes to Windows' permission prompt, which then sets the service up.</summary>
    public bool UserSaysYes { get; set; } = true;

    /// <summary>How many times Windows asked the user for permission.</summary>
    public int Asked { get; private set; }

    public Task<ServiceSetupState> CheckAsync() => Task.FromResult(State);

    public Task<bool> SetUpAsync()
    {
        Asked++;
        if (UserSaysYes)
            State = ServiceSetupState.Ready;
        return Task.FromResult(UserSaysYes);
    }
}
