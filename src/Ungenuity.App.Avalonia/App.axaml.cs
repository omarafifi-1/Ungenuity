using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Ungenuity.App.Avalonia.Services;
using Ungenuity.App.Avalonia.ViewModels;
using Ungenuity.App.Avalonia.Views;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.App.Avalonia;

public sealed class App : Application
{
    private static SingleInstanceCoordinator? s_singleInstanceCoordinator;

    private ServiceProvider? _serviceProvider;
    private IUiDispatcher? _uiDispatcher;
    private MainViewModel? _mainViewModel;
    private MainWindow? _mainWindow;
    private AvaloniaTrayService? _trayService;
    private bool _isExiting;

    internal static void SetSingleInstanceCoordinator(SingleInstanceCoordinator coordinator)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        s_singleInstanceCoordinator = coordinator;
    }

    internal static void ReleaseSingleInstanceCoordinator()
    {
        SingleInstanceCoordinator? coordinator = Interlocked.Exchange(ref s_singleInstanceCoordinator, null);
        coordinator?.Dispose();
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            AvaloniaCommandLineOptions options = AvaloniaCommandLineOptions.Parse(desktop.Args);
            if (options.ShowDesignGallery)
            {
                desktop.MainWindow = new Window
                {
                    Title = "Ungenuity — Design System Gallery",
                    Icon = AvaloniaTrayIconFactory.CreateAppWindowIcon(this),
                    Width = 1280,
                    Height = 800,
                    MinWidth = 1060,
                    MinHeight = 720,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Background = TryGetResource("BgBase", ActualThemeVariant, out object? bg) && bg is IBrush brush
                        ? brush
                        : null,
                    Content = new DesignGalleryView
                    {
                        DataContext = new DesignGalleryViewModel(),
                    },
                };

                base.OnFrameworkInitializationCompleted();
                return;
            }

            _serviceProvider = AvaloniaCompositionRoot.BuildServiceProvider(
                hidTraceEnabled: options.EnableHidTrace,
                topLevelProvider: () => _mainWindow,
                requestShowWindow: BringWindowToFront,
                requestExitApplication: () =>
                {
                    if (_mainWindow is not null)
                    {
                        _mainWindow.MinimizeToTrayOnClose = false;
                    }

                    desktop.Shutdown(0);
                });

            _uiDispatcher = _serviceProvider.GetRequiredService<IUiDispatcher>();
            _mainViewModel = _serviceProvider.GetRequiredService<MainViewModel>();
            _mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            _mainWindow.Icon = AvaloniaTrayIconFactory.CreateAppWindowIcon(this);
            _mainWindow.MinimizeToTrayOnClose = true;
            _trayService = new AvaloniaTrayService(
                this,
                _mainViewModel,
                _mainWindow,
                _serviceProvider.GetRequiredService<IPlatformShellService>());
            desktop.MainWindow = _mainWindow;
            desktop.ShutdownRequested += OnDesktopShutdownRequested;
            desktop.Exit += OnDesktopExit;

            s_singleInstanceCoordinator?.StartListening(_uiDispatcher, BringWindowToFront);

            Dispatcher.UIThread.Post(() => _ = RunPostShowInitializationAsync(), DispatcherPriority.Loaded);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task RunPostShowInitializationAsync()
    {
        if (_mainViewModel is null || _isExiting)
        {
            return;
        }

        try
        {
            using var startupCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await Task.Run(() => _mainViewModel.InitializeAsync(startupCts.Token), startupCts.Token);
            StartupLogger.Log("Avalonia PostShowInitialization completed.");
        }
        catch (OperationCanceledException ex)
        {
            StartupLogger.LogException("AvaloniaPostShowInitializationTimeout", ex);
            SurfaceStartupBanner(
                "Initialization Timed Out",
                "Background headset or audio initialization took longer than expected. You can reconnect from Headset & Sidetone.");
        }
        catch (Exception ex)
        {
            StartupLogger.LogException("AvaloniaPostShowInitialization", ex);
            SurfaceStartupBanner("Initialization Warning", ex.Message);
        }
    }

    private void SurfaceStartupBanner(string title, string message)
    {
        if (_mainViewModel is null || _isExiting)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_mainViewModel is null || _isExiting)
            {
                return;
            }

            _mainViewModel.StatusBannerTitle = title;
            _mainViewModel.StatusBannerMessage = message;
            _mainViewModel.IsStatusBannerError = true;
            _mainViewModel.IsStatusBannerOpen = true;
        });
    }

    private void BringWindowToFront()
    {
        if (_mainWindow is null || _isExiting)
        {
            return;
        }

        void ActivateOnUi()
        {
            if (_mainWindow is null || _isExiting)
            {
                return;
            }

            _mainWindow.ShowInTaskbar = true;

            if (_mainWindow.WindowState == WindowState.Minimized)
            {
                _mainWindow.WindowState = WindowState.Normal;
            }

            if (!_mainWindow.IsVisible)
            {
                _mainWindow.Show();
            }

            if (OperatingSystem.IsWindows())
            {
                bool previousTopmost = _mainWindow.Topmost;
                _mainWindow.Topmost = true;
                _mainWindow.Activate();
                _mainWindow.Topmost = previousTopmost;
            }
            else
            {
                _mainWindow.Activate();
            }

            _mainWindow.Focus();
        }

        if (_uiDispatcher is not null)
        {
            _uiDispatcher.Invoke(ActivateOnUi);
        }
        else
        {
            Dispatcher.UIThread.Post(ActivateOnUi);
        }
    }

    private void OnDesktopShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        if (_mainWindow is not null)
        {
            _mainWindow.MinimizeToTrayOnClose = false;
        }
    }

    private void OnDesktopExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;

        _trayService?.Dispose();
        _trayService = null;

        if (_mainViewModel is not null)
        {
            _mainViewModel.OnWindowVisibilityChanged(false);
            _mainViewModel.Dispose();
            _mainViewModel = null;
        }

        _mainWindow = null;
        _uiDispatcher = null;

        if (_serviceProvider is not null)
        {
            ServiceProvider provider = _serviceProvider;
            _serviceProvider = null;
            try
            {
                if (!Task.Run(() => provider.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3)))
                {
                    StartupLogger.Log("AvaloniaServiceProviderDisposeAsync timed out after 3s during exit.");
                }
            }
            catch (Exception ex)
            {
                StartupLogger.LogException("AvaloniaServiceProviderDisposeAsync", ex);
            }
        }

        ReleaseSingleInstanceCoordinator();
    }
}
