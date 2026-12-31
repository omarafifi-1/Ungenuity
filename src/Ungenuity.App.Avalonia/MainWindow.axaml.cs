using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ungenuity.App.Avalonia.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.App.Avalonia;

public sealed partial class MainWindow : Window
{
    private static readonly SolidColorBrush FallbackDarkWindowBackground = new(Color.FromRgb(0x0A, 0x0D, 0x15));

    private bool _initialWorkingAreaClampApplied;

    public MainWindow()
    {
        InitializeComponent();

        if (OperatingSystem.IsLinux())
        {
            ConfigureLinuxWindowSurface();
        }

        UpdateWindowChromeLayout();
    }

    public MainWindow(MainViewModel viewModel)
        : this()
    {
        DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        viewModel.MicrophoneTabIndex = 2;
    }

    public bool MinimizeToTrayOnClose { get; set; }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (!_initialWorkingAreaClampApplied && WindowState == WindowState.Normal)
        {
            _initialWorkingAreaClampApplied = true;
            ClampInitialSizeToCurrentScreen();
        }

        if (OperatingSystem.IsLinux())
        {
            TransparencyBackgroundFallback = ResolveWindowBackgroundFallback();
        }

        UpdateWindowChromeLayout();
    }

    private void ClampInitialSizeToCurrentScreen()
    {
        Screen? screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
        if (screen is null || screen.Scaling <= 0.0 || screen.WorkingArea.Width <= 0 || screen.WorkingArea.Height <= 0)
        {
            return;
        }

        var workingAreaLogical = new Size(
            screen.WorkingArea.Width / screen.Scaling,
            screen.WorkingArea.Height / screen.Scaling);

        if (workingAreaLogical.Width < MinWidth)
        {
            MinWidth = Math.Floor(workingAreaLogical.Width);
        }

        if (workingAreaLogical.Height < MinHeight)
        {
            MinHeight = Math.Floor(workingAreaLogical.Height);
        }

        Size clamped = WindowChromeState.ClampInitialSizeToWorkingArea(
            new Size(Width, Height),
            new Size(MinWidth, MinHeight),
            workingAreaLogical);

        if (Math.Abs(clamped.Width - Width) > 0.5 || Math.Abs(clamped.Height - Height) > 0.5)
        {
            Width = clamped.Width;
            Height = clamped.Height;

            int pixelWidth = (int)Math.Round(clamped.Width * screen.Scaling);
            int pixelHeight = (int)Math.Round(clamped.Height * screen.Scaling);
            int x = screen.WorkingArea.X + Math.Max(0, (screen.WorkingArea.Width - pixelWidth) / 2);
            int y = screen.WorkingArea.Y + Math.Max(0, (screen.WorkingArea.Height - pixelHeight) / 2);
            Position = new PixelPoint(x, y);
        }
    }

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

        if (change.Property == WindowStateProperty ||
            change.Property == ActualTransparencyLevelProperty ||
            change.Property == OffScreenMarginProperty ||
            change.Property == CanResizeProperty)
        {
            UpdateWindowChromeLayout();
        }
    }

    private void ConfigureLinuxWindowSurface()
    {
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent, WindowTransparencyLevel.None];
        TransparencyBackgroundFallback = ResolveWindowBackgroundFallback();
        Background = Brushes.Transparent;
    }

    private void UpdateWindowChromeLayout()
    {
        if (PART_WindowRoot is null)
        {
            return;
        }

        WindowChromeLayout layout = WindowChromeState.ResolveLayout(
            OperatingSystem.IsLinux(),
            WindowState,
            ActualTransparencyLevel,
            OffScreenMargin,
            CanResize,
            ResolveLinuxRoundedRadius());

        PART_WindowRoot.CornerRadius = layout.CornerRadius;
        PART_WindowRoot.BorderThickness = layout.RootBorderThickness;
        PART_WindowRoot.Padding = layout.RootPadding;

        if (PART_WindowChromeOutline is not null)
        {
            PART_WindowChromeOutline.CornerRadius = layout.CornerRadius;
            PART_WindowChromeOutline.IsVisible = layout.ShowRoundedOutlineOverlay;
        }

        if (PART_LinuxResizeGrips is not null)
        {
            PART_LinuxResizeGrips.IsVisible = layout.ShowLinuxResizeGrips;
        }
    }

    private IBrush ResolveWindowBackgroundFallback()
    {
        if (this.TryFindResource("BgBase", ActualThemeVariant, out object? resource) && resource is IBrush windowBrush)
        {
            return windowBrush;
        }

        if (Application.Current?.TryGetResource("BgBase", ActualThemeVariant, out resource) == true &&
            resource is IBrush appBrush)
        {
            return appBrush;
        }

        return FallbackDarkWindowBackground;
    }

    private double ResolveLinuxRoundedRadius()
    {
        if (this.TryFindResource("RadiusWindow", ActualThemeVariant, out object? resource) &&
            resource is CornerRadius windowRadius)
        {
            return windowRadius.TopLeft;
        }

        if (Application.Current?.TryGetResource("RadiusWindow", ActualThemeVariant, out resource) == true &&
            resource is CornerRadius appRadius)
        {
            return appRadius.TopLeft;
        }

        return WindowChromeState.LinuxRoundedCornerRadius;
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!OperatingSystem.IsLinux() ||
            e.Handled ||
            WindowState == WindowState.FullScreen ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        WindowDecorationsElementRole role = WindowDecorationsElementRole.None;
        for (Visual? current = e.Source as Visual; current is not null && !ReferenceEquals(current, this); current = current.GetVisualParent())
        {
            WindowDecorationsElementRole currentRole = WindowDecorationProperties.GetElementRole(current);
            if (currentRole != WindowDecorationsElementRole.None)
            {
                role = currentRole;
                break;
            }
        }

        if (role != WindowDecorationsElementRole.TitleBar)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            if (CanResize)
            {
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                e.Handled = true;
            }

            return;
        }

        BeginMoveDrag(e);
        e.Handled = true;
    }

    private void OnResizeGripPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!OperatingSystem.IsLinux() ||
            e.Handled ||
            !CanResize ||
            WindowState != WindowState.Normal ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (sender is Control { Tag: WindowEdge edge })
        {
            BeginResizeDrag(edge, e);
            e.Handled = true;
        }
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object? sender, RoutedEventArgs e) =>
        Close();
}
