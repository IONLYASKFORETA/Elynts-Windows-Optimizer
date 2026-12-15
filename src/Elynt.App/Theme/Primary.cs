using System.Windows;
using System.Windows.Controls;

namespace Elynt.App.Theme;

/// <summary>
/// Makes a plain Button the screen's one primary button (Theme.xaml's <c>Button.Primary</c>) only while a view model
/// says it is the next step, so the lead can move from one button to another: Drivers' "Check for a newer driver"
/// leads until a check finds a newer driver, then "Download and install" does.
/// </summary>
public static class Primary
{
    /// <summary>While true, the button wears <c>Button.Primary</c>; while false, the window's plain button style.</summary>
    public static readonly DependencyProperty WhenProperty = DependencyProperty.RegisterAttached(
        "When", typeof(bool), typeof(Primary), new PropertyMetadata(false, (element, e) =>
        {
            if (element is not Button button)
                return;
            // Cleared rather than set to null, which would turn the window's plain button style off too.
            if ((bool)e.NewValue)
                button.Style = (Style)button.FindResource("Button.Primary");
            else
                button.ClearValue(FrameworkElement.StyleProperty);
        }));

    public static bool GetWhen(DependencyObject element) => (bool)element.GetValue(WhenProperty);

    public static void SetWhen(DependencyObject element, bool value) => element.SetValue(WhenProperty, value);
}
