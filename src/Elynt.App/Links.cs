using System.Diagnostics;
using System.Windows.Navigation;

namespace Elynt.App;

/// <summary>Opens a page's links (sources, vendor pages, guides) in the default browser, and pages of Windows' Settings app.</summary>
internal static class Links
{
    /// <summary>Settings › System › Display › Advanced display, where a monitor's refresh rate is chosen.</summary>
    public const string AdvancedDisplaySettings = "ms-settings:display-advanced";

    public static void Open(RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    /// <summary>Opens a page of Windows' Settings app by its ms-settings: address.</summary>
    public static void OpenSettings(string page) => Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
}
