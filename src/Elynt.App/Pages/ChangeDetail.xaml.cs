using System.Windows;
using System.Windows.Controls;
using Elynt.App.ViewModels;

namespace Elynt.App.Pages;

/// <summary>
/// The selected change on Results' By change tab, in the detail pane. Its DataContext is
/// <see cref="MainViewModel.Results"/>.
/// </summary>
public partial class ChangeDetail : UserControl
{
    public ChangeDetail() => InitializeComponent();

    private ResultsPageViewModel Model => (ResultsPageViewModel)DataContext;

    /// <summary>Undoes the change as the Undo history's own Undo does, with no question first: it can be made again.</summary>
    private async void UndoChange(object sender, RoutedEventArgs e) => await Model.UndoChangeAsync();
}
