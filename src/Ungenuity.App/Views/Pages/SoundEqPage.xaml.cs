using System.Windows.Controls;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.App.Views.Pages;

public partial class SoundEqPage : UserControl
{
    public SoundEqPage(MainViewModel viewModel)
    {
        DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
    }
}
