using Elynt.Core.Qos;

namespace Elynt.Core.Tests;

/// <summary>Windows' QoS policies in memory, in the lasting store and the one a restart clears.</summary>
public sealed class FakeQosPolicies : IQosPolicies
{
    private readonly Dictionary<(QosStore, string), QosPolicy> _policies = [];

    /// <summary>Every policy in one store, in name order.</summary>
    public IReadOnlyList<QosPolicy> Policies(QosStore store) =>
        _policies.Where(p => p.Key.Item1 == store).Select(p => p.Value).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();

    public QosPolicy? Find(string name, QosStore store) => _policies.GetValueOrDefault((store, name));

    public void Set(QosPolicy policy, QosStore store) => _policies[(store, policy.Name)] = policy;

    public void Remove(string name, QosStore store) => _policies.Remove((store, name));

    /// <summary>What a restart does: Windows forgets every policy in the active store and keeps the lasting ones.</summary>
    public void Restart()
    {
        foreach (var key in _policies.Keys.Where(k => k.Item1 == QosStore.Active).ToList())
            _policies.Remove(key);
    }
}
