using Elynt.Core;
using Elynt.Core.Drivers;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Tweaks;
using Elynt.Windows;

namespace Elynt.Service;

/// <summary>
/// This PC's readings: keeps each start of Windows from its log as the service starts, and has the Engine read the
/// background load 5 minutes after each sign-in (which keeps any new start too). Polls for sign-ins, because a hosted
/// service gets no session-change messages. The readings are the whole PC's, so its Engine acts as no account.
/// </summary>
internal sealed class ThisPcHost(Catalogue catalogue, ChangeJournal journal, IThisPcStore thisPc, LiveFeed live, ILoggerFactory loggers)
    : BackgroundService
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(5);

    /// <summary>LocalSystem: This PC's readings belong to no account, and recording them touches none.</summary>
    private const string NoAccount = "S-1-5-18";

    private readonly ILogger _log = loggers.CreateLogger<ThisPcHost>();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var load = new WindowsBackgroundLoad();
        var engine = new Engine(
            catalogue,
            new SystemAdapters(
                new WindowsRegistry(NoAccount),
                new WindowsSystemInfo(),
                // Only the inventory is read, for the graphics driver version an update changes: nothing is looked up.
                Drivers: new DriverAdapters(new WindowsDriverInventory(), [], ServicePaths.Downloads,
                    new HttpDownloader(new HttpClient()), new WinTrustSignatureVerifier(), new ProcessInstallerRunner()))
            {
                BootEvents = new WindowsBootEvents(),
                BackgroundLoad = load,
            },
            journal,
            NoAccount,
            logger: loggers.CreateLogger<Engine>(),
            live: live,
            thisPc: thisPc);

        try
        {
            engine.RecordBoots();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Keeping Windows' starts for This PC failed");
        }

        string? user = null;
        var readings = new List<Task>();
        using var timer = new PeriodicTimer(Poll);
        do
        {
            try
            {
                var now = WindowsSessionWatch.ConsoleUser();
                if (now is not null && now != user)
                    readings.Add(ReadAsync(engine, WindowsSessionWatch.ConsoleSignInTime() ?? DateTimeOffset.UtcNow, stoppingToken));
                user = now;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Watching for sign-in for This PC failed");
            }
            readings.RemoveAll(reading => reading.IsCompleted);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    /// <summary>The background load after one sign-in; the Engine leaves it out when the sign-in was too long ago.</summary>
    private async Task ReadAsync(Engine engine, DateTimeOffset signedInAt, CancellationToken stop)
    {
        try
        {
            await engine.RecordBackgroundLoadAsync(signedInAt, stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Reading the background load after the sign-in at {SignedIn} failed", signedInAt);
        }
    }
}
