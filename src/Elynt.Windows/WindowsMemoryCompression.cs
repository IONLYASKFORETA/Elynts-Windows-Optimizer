using Elynt.Core.Memory;

namespace Elynt.Windows;

/// <summary>
/// Windows' memory compression through the documented MMAgent cmdlets in Windows PowerShell (Get-, Enable- and
/// Disable-MMAgent). The service runs them as SYSTEM; a change takes effect when Windows next starts.
/// </summary>
public sealed class WindowsMemoryCompression : IMemoryCompression
{
    public bool? IsEnabled()
    {
        string state;
        try
        {
            state = PowerShell.Run("[string](Get-MMAgent).MemoryCompression", TimeSpan.FromSeconds(30)).Trim();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            // A Windows image without the memory manager agent's cmdlets, or one that doesn't answer: can't tell.
            return null;
        }
        return state switch
        {
            "True" => true,
            "False" => false,
            _ => null,
        };
    }

    public void Enable() => PowerShell.Run("Enable-MMAgent -MemoryCompression", TimeSpan.FromSeconds(60));

    public void Disable() => PowerShell.Run("Disable-MMAgent -MemoryCompression", TimeSpan.FromSeconds(60));
}
