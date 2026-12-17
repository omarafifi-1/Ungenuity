using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.App.Avalonia;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    public MainWindow(MainViewModel viewModel)
        : this()
    {
        DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        viewModel.MicrophoneTabIndex = 2;
    }

    public bool MinimizeToTrayOnClose { get; set; }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.OnWindowVisibilityChanged(false);
        }

        if (MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if ((change.Property == IsVisibleProperty || change.Property == WindowStateProperty) &&
            DataContext is MainViewModel vm)
        {
            vm.OnWindowVisibilityChanged(IsVisible && WindowState != WindowState.Minimized);
        }

        if (change.Property == WindowStateProperty && PART_WindowRoot is not null)
        {
            bool isMaximized = change.GetNewValue<WindowState>() == WindowState.Maximized;
            PART_WindowRoot.Padding = isMaximized ? OffScreenMargin : new Thickness(0);
            PART_WindowRoot.BorderThickness = isMaximized ? new Thickness(0) : new Thickness(1);
        }
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object? sender, RoutedEventArgs e) =>
        Close();
}
