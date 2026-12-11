using System.Windows.Controls;
using Ungenuity.App.ViewModels;

namespace Ungenuity.App.Views.Pages;

public partial class MicrophonePage : UserControl
{
    public MicrophonePage(MainViewModel viewModel)
    {
        DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
    }
}
