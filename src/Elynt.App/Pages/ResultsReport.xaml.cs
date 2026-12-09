using System.Windows;
using System.Windows.Controls;
using Elynt.App.ViewModels;

namespace Elynt.App.Pages;

/// <summary>
/// The selected game's report on Results, in the detail pane. Its DataContext is
/// <see cref="MainViewModel.Results"/>.
/// </summary>
public partial class ResultsReport : UserControl
{
    public ResultsReport() => InitializeComponent();

    private ResultsPageViewModel Model => (ResultsPageViewModel)DataContext;

    /// <summary>Clears the game's play sessions once the user confirms: they can't be brought back.</summary>
    private async void Clear(object sender, RoutedEventArgs e)
    {
        if (Model.Report is not { } report)
            return;
        var answer = ConfirmDialog.Ask(
            Window.GetWindow(this),
            $"Clear {report.Name}'s play sessions?\n\nEvery play session kept for it is deleted, with its numbers and frame times. " +
            "This can't be undone. Its next play is measured as usual.",
            "This can't be undone",
            ConfirmButtons.YesNo,
            ConfirmRisk.Destructive);
        if (answer == ConfirmAnswer.Yes)
            await Model.ClearAsync();
    }
}
