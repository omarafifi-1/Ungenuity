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
    private ServiceProvider? _serviceProvider;
    private MainViewModel? _mainViewModel;
    private MainWindow? _mainWindow;
    private AvaloniaTrayService? _trayService;
    private bool _isExiting;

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
            desktop.Exit += OnDesktopExit;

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

        Dispatcher.UIThread.Post(() =>
        {
            if (_mainWindow is null || _isExiting)
            {
                return;
            }

            if (_mainWindow.WindowState == WindowState.Minimized)
            {
                _mainWindow.WindowState = WindowState.Normal;
            }

            _mainWindow.Show();
            _mainWindow.Activate();
        });
    }

    private async void OnDesktopExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        _trayService?.Dispose();
        _trayService = null;
        _mainViewModel = null;
        _mainWindow = null;

        if (_serviceProvider is not null)
        {
            ServiceProvider provider = _serviceProvider;
            _serviceProvider = null;
            try
            {
                await provider.DisposeAsync();
            }
            catch (Exception ex)
            {
                StartupLogger.LogException("AvaloniaServiceProviderDisposeAsync", ex);
            }
        }
    }
}
