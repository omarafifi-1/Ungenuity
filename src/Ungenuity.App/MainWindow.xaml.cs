using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Ungenuity.App.Services;
using Ungenuity.App.Views.Pages;
using Ungenuity.Presentation.ViewModels;
using Wpf.Ui.Controls;

namespace Ungenuity.App;

public partial class MainWindow : FluentWindow
{
    private readonly MainViewModel _viewModel;
    private readonly IServiceProvider _serviceProvider;

    public MainWindow(MainViewModel viewModel, IServiceProvider serviceProvider)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _viewModel.MicrophoneTabIndex = 1;
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));

        DataContext = _viewModel;
        InitializeComponent();

        Icon = TrayIconFactory.CreateWindowIcon();
        RootNavigation.SetServiceProvider(_serviceProvider);
        RootNavigation.Navigated += OnRootNavigationNavigated;
        Loaded += OnWindowLoaded;
        IsVisibleChanged += OnWindowIsVisibleChanged;
        RenameProfileTextBox.IsVisibleChanged += OnRenameProfileTextBoxIsVisibleChanged;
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

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnWindowLoaded;
        RootNavigation.Navigate(typeof(SoundEqPage));
    }

    private void OnRootNavigationNavigated(NavigationView sender, NavigatedEventArgs args)
    {
        _viewModel.SelectedTabIndex = args.Page switch
        {
            SoundEqPage => 0,
            MicrophonePage => 1,
            HeadsetSidetonePage => 2,
            SettingsSetupPage => 3,
            _ => _viewModel.SelectedTabIndex,
        };
    }

    private void OnWindowIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        _viewModel.OnWindowVisibilityChanged(IsVisible);

    private void OnRenameProfileTextBoxIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (RenameProfileTextBox.IsVisible)
        {
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.Input,
                new Action(() =>
                {
                    RenameProfileTextBox.Focus();
                    RenameProfileTextBox.SelectAll();
                }));
        }
    }
}
