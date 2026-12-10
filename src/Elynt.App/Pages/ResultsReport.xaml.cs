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

    /// <summary>
    /// "Run an on-off test…" beside a change with no before: asks first, since the change will be off in some of the
    /// game's sessions, then starts the test in the game's profile.
    /// </summary>
    private async void RunOnOffTest(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ChangeWithoutBeforeLine change
            && ConfirmDialog.Ask(Window.GetWindow(this), Question.OnOffTest(change.Name, change.Game)))
            await Model.RunOnOffTestAsync(change);
    }

    /// <summary>Clears the game's play sessions once the user confirms: they can't be brought back.</summary>
    private async void Clear(object sender, RoutedEventArgs e)
    {
        if (Model.Report is not { } report)
            return;
        var clear = ConfirmDialog.Ask(Window.GetWindow(this), new Question(
            $"Clear {report.Name}'s play sessions?",
            "Every play session kept for it is deleted, with its numbers and frame times. This can't be undone. Its next play is measured as usual.",
            "Clear them",
            ConfirmRisk.Destructive));
        if (clear)
            await Model.ClearAsync();
    }
}
