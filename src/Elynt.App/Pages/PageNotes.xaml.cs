using System.Windows.Controls;
using System.Windows.Navigation;

namespace Elynt.App.Pages;

/// <summary>What a tweak page says above its list. Its DataContext is the window's <see cref="ViewModels.MainViewModel"/>.</summary>
public partial class PageNotes : UserControl
{
    public PageNotes() => InitializeComponent();

    private void OpenLink(object sender, RequestNavigateEventArgs e) => Links.Open(e);
}
