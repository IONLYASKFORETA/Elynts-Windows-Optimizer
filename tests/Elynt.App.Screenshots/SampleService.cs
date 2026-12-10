using Elynt.Core.Ipc;

namespace Elynt.App.Screenshots;

/// <summary>
/// The sample PC's engine served under the app's own pipe name, as the real service serves it. The tour stops it and
/// starts it again to show the window when the service can't be reached.
/// </summary>
internal sealed class SampleService(EnginePipeServer server)
{
    private CancellationTokenSource _stop = new();
    private Task _serving = Task.CompletedTask;

    public void Start()
    {
        _stop = new CancellationTokenSource();
        var stop = _stop.Token;
        _serving = Task.Run(() => server.RunAsync(stop));
    }

    /// <summary>
    /// Stops listening and drops every client, as a service that stopped would. Never resumes on the window's thread:
    /// Program waits for it there after the window's dispatcher has shut down.
    /// </summary>
    public async Task StopAsync(TimeSpan timeout)
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        try
        {
            await _serving.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopping the server cancels its wait for the next client.
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"The sample service was still serving a client {timeout.TotalSeconds:0} s after it was told to stop.");
        }
        _stop.Dispose();
    }
}
