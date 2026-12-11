using System.ComponentModel;
using System.Windows;
using CloudControl.App.Services;
using CloudControl.App.ViewModels;
using Wpf.Ui.Controls;

namespace CloudControl.App;

public partial class MainWindow : FluentWindow
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;
        InitializeComponent();

        Icon = TrayIconFactory.CreateWindowIcon();
        IsVisibleChanged += OnWindowIsVisibleChanged;
    }

    internal bool AllowClose { get; set; }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    private void OnWindowIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        _viewModel.OnWindowVisibilityChanged(IsVisible);
}
