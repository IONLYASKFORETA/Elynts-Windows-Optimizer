using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Elynt.App.ViewModels;

namespace Elynt.App.Pages;

/// <summary>
/// The selected test's card from PC checks in the detail pane. Its DataContext is <see cref="MainViewModel.PcChecks"/>.
/// </summary>
public partial class TestDetail : UserControl
{
    public TestDetail() => InitializeComponent();

    private PcChecksPageViewModel Model => (PcChecksPageViewModel)DataContext;

    private async void StartTest(object sender, RoutedEventArgs e)
    {
        if (Model.SelectedTest is { } test)
            await Model.StartAsync(test);
    }

    private void OpenLink(object sender, RequestNavigateEventArgs e) => Links.Open(e);
}
