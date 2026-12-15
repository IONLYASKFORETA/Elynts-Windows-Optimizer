using System.Windows;
using System.Windows.Controls;
using Elynt.App.ViewModels;

namespace Elynt.App.Pages;

/// <summary>The Startup list. Its DataContext is the <see cref="StartupPageViewModel"/>.</summary>
public partial class StartupPage : UserControl
{
    public StartupPage() => InitializeComponent();

    private StartupPageViewModel? Model => DataContext as StartupPageViewModel;

    private async void Refresh(object sender, RoutedEventArgs e)
    {
        if (Model is { } model)
            await model.LoadAsync();
    }

    private async void Delete(object sender, RoutedEventArgs e)
    {
        if (Model is { } model && (sender as FrameworkElement)?.DataContext is StartupItemViewModel item)
            await model.DeleteAsync(item);
    }
}
