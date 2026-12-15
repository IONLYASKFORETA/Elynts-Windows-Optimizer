using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using System.Windows.Threading;
using Elynt.App.Theme;
using Elynt.App.ViewModels;

namespace Elynt.App.Pages;

/// <summary>
/// The Overclocking page: GPU and CPU tuning, sensors and BIOS guides, in a second column on a wide page. Its
/// DataContext is the <see cref="ViewModels.MainViewModel"/>.
/// </summary>
public partial class OverclockingPage : UserControl
{
    /// <summary>The room between the two columns.</summary>
    private const double Gap = 24;

    /// <summary>
    /// The page width from which two columns of the reading width fit side by side, with the gap between and the room
    /// the page keeps on its right.
    /// </summary>
    private const double TwoColumnsFrom = 2 * Widths.Reading + Gap + 8;

    public OverclockingPage()
    {
        InitializeComponent();
        SizeChanged += (_, e) => FitColumns(e.NewSize.Width);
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

    /// <summary>
    /// On a wide page, sensors and CPU tuning move into a second column beside GPU tuning, and the BIOS settings move up
    /// under GPU tuning, rather than the page leaving most of a wide window empty.
    /// </summary>
    private void FitColumns(double width)
    {
        var twoColumns = width >= TwoColumnsFrom;
        GapColumn.Width = new GridLength(twoColumns ? Gap : 0);
        SecondColumn.Width = twoColumns ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(SensorsAndCpu, twoColumns ? 2 : 0);
        Grid.SetRow(SensorsAndCpu, twoColumns ? 0 : 1);
        Grid.SetRowSpan(SensorsAndCpu, twoColumns ? 2 : 1);
        Grid.SetRow(BiosPanel, twoColumns ? 1 : 2);
    }

    private void OpenLink(object sender, RequestNavigateEventArgs e) => Links.Open(e);
}
