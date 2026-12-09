using System.Globalization;
using System.Windows.Data;
using Elynt.App.ViewModels;
using Elynt.Core.Tweaks;

namespace Elynt.App.Theme;

/// <summary>
/// A tweak group's notes, for under its header in the tweak list: from the group's name and the page's group notes
/// (<see cref="PageNotesViewModel.GroupAdvice"/>), which are read again whenever the page changes.
/// </summary>
public sealed class GroupNotes : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [string group, IEnumerable<AdviceView> notes] ? PageNotesViewModel.ForGroup(notes, group) : Array.Empty<AdviceView>();

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
