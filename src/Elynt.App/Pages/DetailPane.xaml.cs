using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Elynt.App.ViewModels;

namespace Elynt.App.Pages;

/// <summary>
/// The detail pane: the selected tweak, the selected repair tool with its run, progress and log, or the selected
/// game's profile editor. Its DataContext is the window's <see cref="MainViewModel"/>.
/// </summary>
public partial class DetailPane : UserControl
{
    public DetailPane() => InitializeComponent();

    private MainViewModel Model => (MainViewModel)DataContext;

    private async void RunRepair(object sender, RoutedEventArgs e)
    {
        if (Model.SelectedRepairTool is not { } item)
            return;
        var confirmed = false;
        if (item.View.Confirmation is { } warning)
        {
            if (!ConfirmDialog.Ask(Window.GetWindow(this), new Question($"Run \"{item.Name}\"?", warning, "Run it", ConfirmRisk.Destructive)))
                return;
            confirmed = true;
        }
        await Model.RunRepairAsync(item, item.View.Id, confirmed);
    }

    private async void RunFollowUp(object sender, RoutedEventArgs e)
    {
        if (Model.SelectedRepairTool is not { Result.FollowUpToolId: { } followUpId } item
            || Model.FindRepairTool(followUpId) is not { } followUp)
            return;
        if (ConfirmDialog.Ask(Window.GetWindow(this), new Question(
                $"{followUp.Name}?", $"{followUp.WhatItDoes}\n\n{followUp.RestartText}", "Fix at next restart")))
            await Model.RunRepairAsync(item, followUpId, confirmed: false);
    }

    /// <summary>A blocked tweak's step links to a repair tool: opens the Repair page with that tool selected.</summary>
    private void OpenFix(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkContentElement)?.DataContext is GuideStepRow { Opens: { } target })
            Model.Open(target);
    }

    private void CopyRepairLog(object sender, RoutedEventArgs e)
    {
        if (Model.SelectedRepairTool?.Result?.LogText is { Length: > 0 } log)
            Clipboard.SetText(log);
    }

    /// <summary>Applies the selected per-game tweak to a game the user picks, as its row's button does.</summary>
    private async void ApplyForGame(object sender, RoutedEventArgs e)
    {
        if (Model.SelectedTweak is { } item)
            await Model.ApplyForGameAsync(item);
    }

    /// <summary>Sets the selected pick-one row's choice to the segment pressed, as its row's segments do.</summary>
    private async void Choose(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ChoiceOptionViewModel choice)
            await choice.ChooseAsync();
    }

    private void OpenLink(object sender, RequestNavigateEventArgs e) => Links.Open(e);
}
