using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using System.Windows.Threading;
using Elynt.App.ViewModels;

namespace Elynt.App.Pages;

/// <summary>The Overclocking page: GPU and CPU tuning, sensors and BIOS guides. Its DataContext is the <see cref="ViewModels.MainViewModel"/>.</summary>
public partial class OverclockingPage : UserControl
{
    public OverclockingPage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old)
                old.GuideOpened -= ShowGuide;
            if (e.NewValue is MainViewModel model)
                model.GuideOpened += ShowGuide;
        };
    }

    /// <summary>
    /// A guide a PC check's fix unfolded: the BIOS guides sit below the tuning panels, so the page scrolls to it once
    /// the page is drawn.
    /// </summary>
    private void ShowGuide(BiosPageViewModel.GuideItem guide) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (GuideList.ItemContainerGenerator.ContainerFromItem(guide) is FrameworkElement fold)
                fold.BringIntoView();
        });

    private void OpenLink(object sender, RequestNavigateEventArgs e) => Links.Open(e);
}
