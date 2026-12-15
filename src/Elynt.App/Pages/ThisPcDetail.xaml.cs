using System.Windows.Controls;

namespace Elynt.App.Pages;

/// <summary>
/// This PC's report on Results, in the detail pane: boot time and the background load, outside games. Its DataContext
/// is <see cref="ViewModels.MainViewModel.Results"/>.
/// </summary>
public partial class ThisPcDetail : UserControl
{
    public ThisPcDetail() => InitializeComponent();
}
