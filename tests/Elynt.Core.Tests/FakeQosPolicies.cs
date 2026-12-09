using Elynt.Core.Qos;

namespace Elynt.Core.Tests;

/// <summary>Windows' QoS policies in memory, in the lasting store and the one a restart clears.</summary>
public sealed class FakeQosPolicies : IQosPolicies
{
    private readonly Dictionary<(QosStore, string), QosPolicy> _policies = [];

    /// <summary>Every policy in one store, in name order.</summary>
    public IReadOnlyList<QosPolicy> Policies(QosStore store) =>
        _policies.Where(p => p.Key.Item1 == store).Select(p => p.Value).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();

    public QosPolicy? Find(string name, QosStore store) => _policies.GetValueOrDefault((store, name.ToLowerInvariant()));

    /// <summary>As Windows does, names are found whatever their case, and the active store keeps a policy's name and path in lower case.</summary>
    public void Set(QosPolicy policy, QosStore store) =>
        _policies[(store, policy.Name.ToLowerInvariant())] = store == QosStore.Active
            ? policy with { Name = policy.Name.ToLowerInvariant(), App = policy.App.ToLowerInvariant() }
            : policy;

    public void Remove(string name, QosStore store) => _policies.Remove((store, name.ToLowerInvariant()));

    /// <summary>What a restart does: Windows forgets every policy in the active store and keeps the lasting ones.</summary>
    public void Restart()
    {
        foreach (var key in _policies.Keys.Where(k => k.Item1 == QosStore.Active).ToList())
            _policies.Remove(key);
    }
}
