using System.Windows.Controls;
using System.Windows.Navigation;

namespace Elynt.App.Pages;

/// <summary>Advice as folds. Its DataContext is the list of <see cref="Core.Tweaks.AdviceView"/> to show.</summary>
public partial class AdviceFolds : UserControl
{
    public AdviceFolds() => InitializeComponent();

    private void OpenLink(object sender, RequestNavigateEventArgs e) => Links.Open(e);
}
