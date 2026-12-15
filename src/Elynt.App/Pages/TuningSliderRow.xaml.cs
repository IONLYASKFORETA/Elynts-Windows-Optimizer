using System.Windows.Controls;
using System.Windows.Input;

namespace Elynt.App.Pages;

/// <summary>One GPU or CPU tuning slider's row. Its DataContext is a <see cref="ViewModels.TuningSliderViewModel"/>.</summary>
public partial class TuningSliderRow : UserControl
{
    public TuningSliderRow() => InitializeComponent();

    /// <summary>Enter takes the typed value, as leaving the box does.</summary>
    private void CommitOnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox box)
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }
}
