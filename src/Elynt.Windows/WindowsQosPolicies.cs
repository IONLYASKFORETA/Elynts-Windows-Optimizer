using System.Text.Json;
using Elynt.Core.Qos;

namespace Elynt.Windows;

/// <summary>
/// Windows' QoS policies through its own NetQos PowerShell module (Get/New/Remove-NetQosPolicy), the documented way to
/// manage them. Without <c>-PolicyStore</c> the cmdlets use the PC's own store, whose policies last across restarts;
/// <c>ActiveStore</c> holds policies that Windows drops when it restarts. Changing them needs admin rights, which the
/// service has.
/// </summary>
public sealed class WindowsQosPolicies : IQosPolicies
{
    public QosPolicy? Find(string name, QosStore store)
    {
        // A missing policy is a quiet error, but it still leaves PowerShell's exit code at 1 unless the script says 0.
        var json = PowerShell(
            $"Get-NetQosPolicy -Name {Quote(name)}{StoreArgument(store)} -ErrorAction SilentlyContinue | " +
            "Select-Object Name, AppPathNameMatchCondition, DSCPAction, ThrottleRateAction | ConvertTo-Json -Compress; exit 0");
        return string.IsNullOrWhiteSpace(json) ? null : Parse(json);
    }

    public void Set(QosPolicy policy, QosStore store)
    {
        var actions = (policy.Dscp is { } dscp ? $" -DSCPAction {dscp}" : "") +
            (policy.ThrottleBitsPerSecond is { } bits ? $" -ThrottleRateActionBitsPerSecond {bits}" : "");
        // A policy of the same name is replaced: New-NetQosPolicy refuses a name that is already there.
        PowerShell(
            $"Remove-NetQosPolicy -Name {Quote(policy.Name)}{StoreArgument(store)} -Confirm:$false -ErrorAction SilentlyContinue; " +
            $"New-NetQosPolicy -Name {Quote(policy.Name)} -AppPathNameMatchCondition {Quote(policy.App)}{actions} " +
            $"-NetworkProfile All{StoreArgument(store)} | Out-Null");
    }

    /// <summary>
    /// A policy that isn't there is left at that, quietly: after a restart the active store's policies are already gone,
    /// and Remove-NetQosPolicy alone would call that an error. A policy that is there but can't be removed still throws.
    /// </summary>
    public void Remove(string name, QosStore store) =>
        PowerShell(
            $"if (Get-NetQosPolicy -Name {Quote(name)}{StoreArgument(store)} -ErrorAction SilentlyContinue) " +
            $"{{ Remove-NetQosPolicy -Name {Quote(name)}{StoreArgument(store)} -Confirm:$false }}; exit 0");

    /// <summary>
    /// One policy as Get-NetQosPolicy gives it: DSCPAction is -1 and ThrottleRateAction 0 when the policy doesn't set them.
    /// </summary>
    public static QosPolicy Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var policy = document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement[0] : document.RootElement;
        var dscp = policy.GetProperty("DSCPAction") is { ValueKind: JsonValueKind.Number } d ? d.GetInt32() : -1;
        var throttle = policy.GetProperty("ThrottleRateAction") is { ValueKind: JsonValueKind.Number } t ? t.GetUInt64() : 0;
        return new QosPolicy(
            policy.GetProperty("Name").GetString() ?? "",
            policy.GetProperty("AppPathNameMatchCondition").GetString() ?? "",
            dscp < 0 ? null : dscp,
            throttle == 0 ? null : throttle);
    }

    private static string StoreArgument(QosStore store) => store == QosStore.Active ? " -PolicyStore ActiveStore" : "";

    private static string Quote(string text) => Windows.PowerShell.Quote(text);

    private static string PowerShell(string command) =>
        Windows.PowerShell.Run($"Import-Module NetQos; {command}", TimeSpan.FromSeconds(30));
}
