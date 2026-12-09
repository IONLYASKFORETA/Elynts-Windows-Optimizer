using Elynt.Core;
using Elynt.Core.Journal;
using Elynt.Core.Profiles;
using Elynt.Core.Qos;
using Elynt.Core.Tweaks;

namespace Elynt.Windows.Tests;

/// <summary>
/// A per-game profile's upload cap through the Engine's profile commands against Windows' real QoS policies, on CI's
/// throwaway machines: a throttle policy in the active store while the game runs, gone after it closes, and recovery
/// quiet when a restart already dropped it. Whether the cap slows an upload already running is checked on a real PC.
/// </summary>
public sealed class RealUploadCapTests
{
    private const string Game = @"C:\ElyntOptimizerTests\game.exe";
    private const string Backup = @"C:\ElyntOptimizerTests\backup.exe";
    private const ulong OneMegabit = 1_000_000;

    private readonly WindowsQosPolicies _qos = new();
    private readonly InMemoryJournalStore _journal = new();
    private readonly InMemoryProfileStore _profiles = new();

    public RealUploadCapTests() =>
        Assert.SkipUnless(RealRegistryRoundTripTests.OnDisposableRunner,
            "Changes the PC's QoS policies, so it only runs on CI's throwaway machines as admin.");

    private Engine NewEngine() => new(
        Catalogue.Default,
        new SystemAdapters(new WindowsRegistry(System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value), new WindowsSystemInfo())
        {
            Qos = _qos,
        },
        new ChangeJournal(_journal),
        "test",
        profiles: _profiles);

    private Engine EngineWithCap()
    {
        var engine = NewEngine();
        var saved = engine.SaveProfile(new GameProfile(Game) { UploadCap = new UploadCap(Backup, OneMegabit) });
        Assert.True(saved.Succeeded, saved.Message);
        return engine;
    }

    private static string PolicyName => CapUploads.PolicyNameFor(Backup);

    [Fact]
    public void The_cap_is_an_active_store_throttle_policy_while_the_game_runs_and_gone_after()
    {
        var engine = EngineWithCap();
        try
        {
            var started = engine.StartProfile(Game, processId: 0);
            var during = (_qos.Find(PolicyName, QosStore.Active), _qos.Find(PolicyName, QosStore.Persistent));
            var stopped = engine.StopProfile(Game);

            Assert.True(started.Succeeded, started.Message);
            Assert.Equal((new QosPolicy(PolicyName, Backup, ThrottleBitsPerSecond: OneMegabit), (QosPolicy?)null), during);
            Assert.True(stopped.Succeeded, stopped.Message);
            Assert.Null(_qos.Find(PolicyName, QosStore.Active));
        }
        finally
        {
            if (_qos.Find(PolicyName, QosStore.Active) is not null)
                _qos.Remove(PolicyName, QosStore.Active);
        }
    }

    [Fact]
    public void Recovery_after_a_restart_dropped_the_cap_changes_nothing_and_reports_no_problem()
    {
        var engine = EngineWithCap();
        try
        {
            Assert.True(engine.StartProfile(Game, processId: 0).Succeeded);
            // What a restart does to the active store; the service then starts again and recovers.
            _qos.Remove(PolicyName, QosStore.Active);

            var recovered = NewEngine().RecoverTemporaryChanges();

            Assert.True(recovered.Succeeded, recovered.Message);
            Assert.Null(_qos.Find(PolicyName, QosStore.Active));
            Assert.Empty(new ChangeJournal(_journal).UsersWithTemporaryChanges());
        }
        finally
        {
            if (_qos.Find(PolicyName, QosStore.Active) is not null)
                _qos.Remove(PolicyName, QosStore.Active);
        }
    }
}
