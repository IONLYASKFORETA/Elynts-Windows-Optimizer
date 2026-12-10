using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Elynt.App.ViewModels;

namespace Elynt.App.Pages;

/// <summary>
/// The selected PC check row in the detail pane. Its DataContext is <see cref="MainViewModel.PcChecks"/>.
/// </summary>
public partial class CheckDetail : UserControl
{
    public CheckDetail() => InitializeComponent();

    private PcChecksPageViewModel Model => (PcChecksPageViewModel)DataContext;

    private async void Fix(object sender, RoutedEventArgs e)
    {
        if (Model.SelectedCheck is { } row)
            await Model.FixAsync(row);
    }

    /// <summary>One of the row's other fixes: the button's own fix.</summary>
    private async void FixWith(object sender, RoutedEventArgs e)
    {
        if (Model.SelectedCheck is { } row && sender is FrameworkElement { DataContext: Elynt.Core.Checks.FixView fix })
            await Model.FixAsync(row, fix);
    }

    private async void Dismiss(object sender, RoutedEventArgs e)
    {
        if (Model.SelectedCheck is { } row)
            await Model.DismissAsync(row);
    }

    private async void ShowAgain(object sender, RoutedEventArgs e)
    {
        if (Model.SelectedCheck is { } row)
            await Model.ShowAgainAsync(row);
    }

    private void OpenLink(object sender, RequestNavigateEventArgs e) => Links.Open(e);
}
