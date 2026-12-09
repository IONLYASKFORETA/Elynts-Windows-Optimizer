using System.Windows;
using System.Windows.Controls;
using Elynt.App.ViewModels;

namespace Elynt.App.Pages;

/// <summary>
/// The PC checks page's tests and check rows. Its DataContext is the window's <see cref="MainViewModel"/>; the rows
/// read <see cref="MainViewModel.PcChecks"/>.
/// </summary>
public partial class PcChecksPage : UserControl
{
    public PcChecksPage() => InitializeComponent();

    private PcChecksPageViewModel Checks => ((MainViewModel)DataContext).PcChecks;

    private async void Fix(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is CheckRow row)
            await Checks.FixAsync(row);
    }

    private async void ShowAgain(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is CheckRow row)
        {
            Checks.SelectedCheck = row;
            await Checks.ShowAgainAsync(row);
        }
    }

    private async void StartTest(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is CheckTestCard test)
            await test.Start();
    }

    private async void CheckAgain(object sender, RoutedEventArgs e) => await Checks.RunAsync();
}
