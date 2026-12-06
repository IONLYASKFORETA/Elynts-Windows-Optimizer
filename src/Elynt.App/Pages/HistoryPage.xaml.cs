using System.Windows;
using System.Windows.Controls;
using Elynt.App.ViewModels;

namespace Elynt.App.Pages;

/// <summary>The Undo history, with drift above it. Its DataContext is the window's <see cref="MainViewModel"/>.</summary>
public partial class HistoryPage : UserControl
{
    // About what the title, the search and the table's header take, so the list below keeps at least 30% of the page.
    private const double TitleSearchAndHeader = 210;

    public HistoryPage()
    {
        InitializeComponent();
        // The list owns its scrolling (that is what keeps months of changes quick), so what sits above it scrolls on
        // its own and never takes the list's room.
        SizeChanged += (_, e) => AboveList.MaxHeight = Math.Max(100, e.NewSize.Height * 0.7 - TitleSearchAndHeader);
    }

    private MainViewModel Model => (MainViewModel)DataContext;

    private async void ReapplyAllDrift(object sender, RoutedEventArgs e) => await Model.Drift!.ReapplyAllAsync();

    private async void ReapplyTickedDrift(object sender, RoutedEventArgs e) => await Model.Drift!.ReapplyTickedAsync();

    private async void UndoChange(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is HistoryItemViewModel item)
            await Model.UndoAsync(item);
    }

    private async void RestoreEverything(object sender, RoutedEventArgs e)
    {
        var answer = ConfirmDialog.Ask(
            Window.GetWindow(this),
            "Undo every change the app made that is still in place, newest first?\n\nAnything something else has changed since is left alone and listed. Changes that can't be undone are left as they are.",
            "Restore everything",
            ConfirmButtons.OkCancel,
            ConfirmRisk.Destructive);
        if (answer == ConfirmAnswer.Ok)
            await Model.RestoreEverythingAsync();
    }
}
