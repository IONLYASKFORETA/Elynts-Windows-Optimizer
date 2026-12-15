using System.Windows;
using System.Windows.Controls;
using Elynt.App.ViewModels;

namespace Elynt.App.Pages;

/// <summary>
/// The spot test in a game's report on Results. Its DataContext is <see cref="ResultsPageViewModel.Spot"/>.
/// </summary>
public partial class SpotTestPanel : UserControl
{
    public SpotTestPanel() => InitializeComponent();

    private SpotTestViewModel Model => (SpotTestViewModel)DataContext;

    private async void Pick(object sender, RoutedEventArgs e) => await Model.PickAsync();

    private void Cancel(object sender, RoutedEventArgs e) => Model.CancelPick();

    private async void Start(object sender, RoutedEventArgs e) => await Model.StartAsync();

    private async void End(object sender, RoutedEventArgs e) => await Model.EndAsync();

    private async void RunAgain(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is SpotRunLine run)
            await Model.RunAgainAsync(run);
    }
}
