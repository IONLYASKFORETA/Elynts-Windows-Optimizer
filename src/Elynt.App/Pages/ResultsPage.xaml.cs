using System.Windows.Controls;

namespace Elynt.App.Pages;

/// <summary>
/// The Results page's list of games with play sessions. Its DataContext is the window's
/// <see cref="ViewModels.MainViewModel"/>; the list itself reads <see cref="ViewModels.MainViewModel.Results"/>.
/// </summary>
public partial class ResultsPage : UserControl
{
    public ResultsPage() => InitializeComponent();
}
