using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Elynt.App.ViewModels;

namespace Elynt.App.Pages;

/// <summary>
/// The update channel, Animated accents, every tray note switch and About. Its DataContext is the window's
/// <see cref="MainViewModel"/>; the tray note switches are the shared <see cref="TrayNoteSettings.Current"/>.
/// </summary>
public partial class SettingsPage : UserControl
{
    public SettingsPage() => InitializeComponent();

    private void OpenLink(object sender, RequestNavigateEventArgs e) => Links.Open(e);

    /// <summary>Copies the newest app, service and repair logs, as the Repair page's button does.</summary>
    private void CopyAppLog(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(AppLog.BugReport());
        AppLogStatus.Text = "Copied. Paste it into a message to Aden.";
    }
}
