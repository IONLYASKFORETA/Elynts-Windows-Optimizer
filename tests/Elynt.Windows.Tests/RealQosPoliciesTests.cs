using Elynt.Core.Qos;

namespace Elynt.Windows.Tests;

/// <summary>
/// Windows' QoS policies through the NetQos module: reading Get-NetQosPolicy's answer anywhere, and creating, replacing
/// and removing a policy in each store on CI's throwaway machines. Whether Windows then marks a game's packets is
/// checked on a real PC.
/// </summary>
public sealed class RealQosPoliciesTests
{
    [Fact]
    public void A_policy_that_only_marks_packets_reads_back_without_a_throttle()
    {
        var policy = WindowsQosPolicies.Parse(
            """{"Name":"Elynt game priority shooter.exe 0A1B2C3D","AppPathNameMatchCondition":"C:\\Games\\shooter.exe","DSCPAction":46,"ThrottleRateAction":0}""");

        Assert.Equal(new QosPolicy("Elynt game priority shooter.exe 0A1B2C3D", @"C:\Games\shooter.exe", Dscp: 46), policy);
    }

    [Fact]
    public void A_policy_that_only_limits_sending_reads_back_without_a_mark()
    {
        var policy = WindowsQosPolicies.Parse(
            """[{"Name":"Upload cap","AppPathNameMatchCondition":"sync.exe","DSCPAction":-1,"ThrottleRateAction":1000000}]""");

        Assert.Equal(new QosPolicy("Upload cap", "sync.exe", ThrottleBitsPerSecond: 1_000_000), policy);
    }

    [Theory]
    [InlineData(QosStore.Persistent)]
    [InlineData(QosStore.Active)]
    public void A_policy_is_created_replaced_and_removed(QosStore store)
    {
        Assert.SkipUnless(RealRegistryRoundTripTests.OnDisposableRunner,
            "Changes the PC's QoS policies, so it only runs on CI's throwaway machines as admin.");
        var qos = new WindowsQosPolicies();
        var marked = new QosPolicy($"Elynt test {Guid.NewGuid():N}", @"C:\ElyntOptimizerTests\game.exe", Dscp: 46);
        try
        {
            Assert.Null(qos.Find(marked.Name, store));

            qos.Set(marked, store);
            Assert.Equal(marked, qos.Find(marked.Name, store));

            var capped = marked with { Dscp = null, ThrottleBitsPerSecond = 8_000_000 };
            qos.Set(capped, store);
            Assert.Equal(capped, qos.Find(marked.Name, store));

            qos.Remove(marked.Name, store);
            Assert.Null(qos.Find(marked.Name, store));
        }
        finally
        {
            if (qos.Find(marked.Name, store) is not null)
                qos.Remove(marked.Name, store);
        }
    }

    /// <summary>What undo meets after a restart: Windows has already dropped the active store's policy.</summary>
    [Theory]
    [InlineData(QosStore.Persistent)]
    [InlineData(QosStore.Active)]
    public void Removing_a_policy_that_isn_t_there_changes_nothing(QosStore store)
    {
        Assert.SkipUnless(RealRegistryRoundTripTests.OnDisposableRunner,
            "Reads the PC's QoS policies as admin, so it only runs on CI's throwaway machines.");
        var qos = new WindowsQosPolicies();
        var name = $"Elynt test {Guid.NewGuid():N}";

        qos.Remove(name, store);

        Assert.Null(qos.Find(name, store));
    }
}
