using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Qos;

/// <summary>Where Windows keeps a QoS policy.</summary>
public enum QosStore
{
    /// <summary>Kept on the PC (New-NetQosPolicy's default store), so it lasts through a restart until removed.</summary>
    Persistent,

    /// <summary>
    /// Kept in memory only (ActiveStore): Windows forgets it at the next restart, so a change made while a game runs
    /// can't outlive a crash.
    /// </summary>
    Active,
}

/// <summary>
/// One Windows QoS policy for one program's outgoing traffic, on every network (domain, private and public): a DSCP
/// priority mark, a send-rate limit, or both.
/// </summary>
/// <param name="Name">The policy's name, which is how Windows finds it.</param>
/// <param name="App">The program it matches, by its full .exe path.</param>
/// <param name="Dscp">The DSCP value (0–63) put on the program's packets, or null to leave them unmarked.</param>
/// <param name="ThrottleBitsPerSecond">The most the program may send, in bits per second, or null for no limit.</param>
public sealed record QosPolicy(string Name, string App, int? Dscp = null, ulong? ThrottleBitsPerSecond = null)
{
    /// <summary>
    /// The app's name for its policy for one program: what it does and the .exe's name, for anyone reading Windows' list,
    /// and a short hash of the full path, so two programs whose .exe is named alike get a policy each.
    /// </summary>
    /// <param name="purpose">What the policy does, such as "game priority".</param>
    public static string NameFor(string purpose, string exePath)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(exePath.ToUpperInvariant()));
        return $"Elynt {purpose} {exePath[(exePath.LastIndexOf('\\') + 1)..]} {Convert.ToHexString(hash, 0, 4)}";
    }

    /// <summary>
    /// Windows matches policy names and paths whatever their case, and its active store gives both back in lower case, so
    /// two policies that differ only in case are the same one.
    /// </summary>
    public bool Equals(QosPolicy? other) =>
        other is not null &&
        string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(App, other.App, StringComparison.OrdinalIgnoreCase) &&
        Dscp == other.Dscp &&
        ThrottleBitsPerSecond == other.ThrottleBitsPerSecond;

    public override int GetHashCode() =>
        HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(Name), StringComparer.OrdinalIgnoreCase.GetHashCode(App), Dscp, ThrottleBitsPerSecond);

    public override string ToString()
    {
        var actions = new List<string>();
        if (Dscp is { } dscp)
            actions.Add($"mark its packets DSCP {dscp}");
        if (ThrottleBitsPerSecond is { } bits)
            actions.Add($"limit what it sends to {bits / 1000.0:0.###} kbit/s");
        return $"\"{Name}\" for {App}: {string.Join(" and ", actions)}";
    }
}

/// <summary>
/// Windows' policy-based QoS, through the NetQos policies (New-, Get- and Remove-NetQosPolicy). The real adapter needs
/// administrator rights, which the service has; the fake holds policies in memory.
/// </summary>
public interface IQosPolicies
{
    /// <summary>The policy with this name in this store, or null when there is none.</summary>
    QosPolicy? Find(string name, QosStore store);

    /// <summary>Creates the policy in this store, replacing one of the same name.</summary>
    void Set(QosPolicy policy, QosStore store);

    /// <summary>Removes the policy with this name from this store. Nothing happens when there is none.</summary>
    void Remove(string name, QosStore store);
}

/// <summary>
/// A tweak step that puts one QoS policy in place: the Network group's game traffic priority (a lasting DSCP mark), and
/// a profile's upload cap for one app while a game runs (a send-rate limit in <see cref="QosStore.Active"/>). Undo
/// removes the policy, or puts back the one of the same name that was there before.
/// </summary>
public sealed record QosPolicyStep(QosPolicy Policy, QosStore PolicyStore) : TweakStep
{
    public override ChangeTarget Target => new QosPolicyTarget(Policy, PolicyStore);

    public override string DescribeChange() =>
        PolicyStore == QosStore.Active
            ? $"Add the QoS policy {Policy} until the next restart (New-NetQosPolicy -PolicyStore ActiveStore)"
            : $"Add the QoS policy {Policy} (New-NetQosPolicy)";

    public override bool IsApplied(SystemAdapters system) => Policy.Equals(Policies(system).Find(Policy.Name, PolicyStore));

    public override StepRecord Capture(SystemAdapters system) => new QosPolicyRecord(PolicyStore, Policies(system).Find(Policy.Name, PolicyStore), Policy);

    public override void Apply(SystemAdapters system) => Policies(system).Set(Policy, PolicyStore);

    internal static IQosPolicies Policies(SystemAdapters system) =>
        system.Qos ?? throw new InvalidOperationException("Windows' network priority and upload limit settings can't be reached on this PC.");
}

/// <summary>The QoS policy of that name as it was before the app set <paramref name="After"/>; null when there was none.</summary>
public sealed record QosPolicyRecord(QosStore Store, QosPolicy? Before, QosPolicy After) : StepRecord
{
    /// <summary>QoS policies are the PC's, whoever is signed in.</summary>
    public override bool AffectsEveryAccount() => true;

    /// <summary>
    /// A policy that is gone while there was none before isn't a conflict: a restart clears <see cref="QosStore.Active"/>,
    /// and removing it again changes nothing.
    /// </summary>
    public override string? FindConflict(SystemAdapters system)
    {
        var now = QosPolicyStep.Policies(system).Find(After.Name, Store);
        if (After.Equals(now) || Equals(Before, now))
            return null;
        return $"Something else {(now is null ? "removed" : "changed")} {Plainly()}.";
    }

    /// <summary>The policy as a player knows it: "the network priority the app set for shooter.exe".</summary>
    private string Plainly()
    {
        var what = (After.Dscp, After.ThrottleBitsPerSecond) switch
        {
            (not null, not null) => "the network priority and upload limit",
            (null, not null) => "the upload limit",
            _ => "the network priority",
        };
        return $"{what} the app set for {WinPath.FileName(After.App)}";
    }

    public override void Undo(SystemAdapters system)
    {
        var policies = QosPolicyStep.Policies(system);
        if (Before is null)
            policies.Remove(After.Name, Store);
        else
            policies.Set(Before, Store);
    }
}
