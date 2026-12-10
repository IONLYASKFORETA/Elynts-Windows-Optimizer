using System.Windows;
using System.Windows.Controls;
using Elynt.App.ViewModels;
using Elynt.Core.Tweaks;

namespace Elynt.App.Pages;

/// <summary>
/// The Home page. Its DataContext is the window's <see cref="MainViewModel"/>. While the page is on screen (shown,
/// and the window not minimised or hidden) its temperatures refresh; the cards re-flow to the page's width, which stops
/// at the rows width (<see cref="Theme.Widths.Rows"/>), and on a wide page the section cards move into a second column
/// beside everything else rather than leaving the rest of the page empty.
/// </summary>
public partial class HomePage : UserControl
{
    public static readonly DependencyProperty StatColumnsProperty =
        DependencyProperty.Register(nameof(StatColumns), typeof(int), typeof(HomePage), new PropertyMetadata(4));

    public static readonly DependencyProperty SectionColumnsProperty =
        DependencyProperty.Register(nameof(SectionColumns), typeof(int), typeof(HomePage), new PropertyMetadata(5));

    /// <summary>The page width from which the section cards sit beside the rest rather than under it.</summary>
    private const double TwoColumnsFrom = 1800;

    private Window? _window;

    public HomePage()
    {
        InitializeComponent();
        SizeChanged += (_, e) => FitColumns(e.NewSize.Width);
        IsVisibleChanged += (_, _) => UpdateActive();
        Loaded += (_, _) =>
        {
            _window = Window.GetWindow(this);
            if (_window is not null)
                _window.StateChanged += OnWindowStateChanged;
            UpdateActive();
        };
        Unloaded += (_, _) =>
        {
            if (_window is not null)
                _window.StateChanged -= OnWindowStateChanged;
            _window = null;
        };
    }

    /// <summary>Stat cards per row: four, or two when the page is narrow.</summary>
    public int StatColumns
    {
        get => (int)GetValue(StatColumnsProperty);
        set => SetValue(StatColumnsProperty, value);
    }

    /// <summary>Section cards per row: five under the lists on a wide page, fewer as it narrows, three in the second column.</summary>
    public int SectionColumns
    {
        get => (int)GetValue(SectionColumnsProperty);
        set => SetValue(SectionColumnsProperty, value);
    }

    private MainViewModel? Model => DataContext as MainViewModel;

    private void FitColumns(double width)
    {
        StatColumns = width >= 700 ? 4 : 2;
        var twoColumns = width >= TwoColumnsFrom;
        SecondColumn.Width = twoColumns ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(SectionsPanel, twoColumns ? 1 : 0);
        Grid.SetRow(SectionsPanel, twoColumns ? 0 : 1);
        // Beside the rest, the SECTIONS label lines up with the top of the This PC card.
        SectionsPanel.Margin = twoColumns ? new Thickness(24, -20, 0, 0) : new Thickness(0);
        SectionColumns = twoColumns ? 3 : width >= 1100 ? 5 : width >= 700 ? 3 : 2;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateActive();

    private void UpdateActive()
    {
        if (Model is { } model)
            model.HomePage.Active = IsVisible && _window?.WindowState != WindowState.Minimized;
    }

    private async void OpenWorth(object sender, RoutedEventArgs e)
    {
        if (Model is { } model && (sender as FrameworkElement)?.DataContext is WorthALookItem item)
            await model.HomePage.OpenAsync(item);
    }

    private void OpenNewestResult(object sender, RoutedEventArgs e)
    {
        if (Model is { HomePage.NewestResult: { } result } model)
            model.Open(result.Opens);
    }

    private void RestartNow(object sender, RoutedEventArgs e) => Model?.HomePage.RestartNow();

    private void OpenWaiting(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is HomeViewModel.WaitingItem { Page: { } page })
            Model?.HomePage.Open(page);
    }

    private void OpenSection(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SectionCard card)
            Model?.HomePage.Open(card.Section);
    }

    private void OpenOverclocking(object sender, RoutedEventArgs e) => Model?.HomePage.Open(Sections.Overclocking);
}
