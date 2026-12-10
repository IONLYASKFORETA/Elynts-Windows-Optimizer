using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Elynt.App.ViewModels;

namespace Elynt.App.Pages;

/// <summary>
/// The PC checks page's tests and check rows. Its DataContext is the window's <see cref="MainViewModel"/>; the rows
/// read <see cref="MainViewModel.PcChecks"/>.
/// </summary>
public partial class PcChecksPage : UserControl
{
    public static readonly DependencyProperty TestColumnsProperty =
        DependencyProperty.Register(nameof(TestColumns), typeof(int), typeof(PcChecksPage), new PropertyMetadata(2));

    public PcChecksPage()
    {
        InitializeComponent();
        SizeChanged += (_, e) => FitColumns(e.NewSize.Width);
    }

    /// <summary>Test cards side by side: up to four on a wide page, two on a narrow one, and no empty columns.</summary>
    public int TestColumns
    {
        get => (int)GetValue(TestColumnsProperty);
        set => SetValue(TestColumnsProperty, value);
    }

    private void FitColumns(double width) =>
        TestColumns = Math.Max(1, Math.Min(DataContext is MainViewModel model ? model.PcChecks.Tests.Count : 2, width >= 700 ? 4 : 2));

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
            await Checks.StartAsync(test);
    }

    private void OpenLink(object sender, RequestNavigateEventArgs e) => Links.Open(e);

    private async void CheckAgain(object sender, RoutedEventArgs e) => await Checks.RunAsync();
}
