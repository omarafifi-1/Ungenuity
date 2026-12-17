using System.Windows.Controls;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.App.Views.Pages;

public partial class HeadsetSidetonePage : UserControl
{
    public HeadsetSidetonePage(MainViewModel viewModel)
    {
        DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
    }
}
