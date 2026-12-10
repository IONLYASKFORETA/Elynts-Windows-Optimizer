using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Shell;
using Elynt.App.ViewModels;

namespace Elynt.App.Theme;

/// <summary>
/// A sidebar item's orange dot from a page's name and <see cref="LongJobs.Running"/>: shown while a job runs on the page,
/// with what the job is doing as its tooltip.
/// </summary>
public sealed class JobOnPage : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var job = values is [string page, IReadOnlyDictionary<string, string> running] && running.TryGetValue(page, out var text) ? text : null;
        if (targetType == typeof(Visibility))
            return job is null ? Visibility.Collapsed : Visibility.Visible;
        // No job, no tooltip.
        return job ?? DependencyProperty.UnsetValue;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>The long jobs' <see cref="TaskbarState"/> as the taskbar button's own progress state.</summary>
public sealed class TaskbarProgress : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        TaskbarState.Normal => TaskbarItemProgressState.Normal,
        TaskbarState.Indeterminate => TaskbarItemProgressState.Indeterminate,
        TaskbarState.Error => TaskbarItemProgressState.Error,
        _ => TaskbarItemProgressState.None,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
