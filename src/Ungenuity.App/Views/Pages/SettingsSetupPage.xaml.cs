using System.Windows.Controls;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.App.Views.Pages;

public partial class SettingsSetupPage : UserControl
{
    public SettingsSetupPage(MainViewModel viewModel)
    {
        DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
    }
}
