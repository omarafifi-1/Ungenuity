using System.Diagnostics;
using System.Drawing;
using System.Windows;
using System.Windows.Threading;
using Ungenuity.App.Services;
using Ungenuity.App.Views.Pages;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;
using Ungenuity.Audio.Windows.Diagnostics;
using Ungenuity.Audio.Windows.Dsp;
using Ungenuity.Audio.Windows.Endpoints;
using Ungenuity.Audio.Windows.Input;
using Ungenuity.Audio.Windows.Profiles;
using Ungenuity.Audio.Windows.Spatial;
using Ungenuity.Core.Interfaces;
using Ungenuity.Hardware.Hid.Diagnostics;
using Ungenuity.Hardware.Hid.Drivers;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Registry;
using Hardcodet.Wpf.TaskbarNotification;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;

namespace Ungenuity.App;

public partial class App : Application
{
    private SingleInstanceGuard? _singleInstanceGuard;
    private ServiceProvider? _serviceProvider;
    private TaskbarIcon? _trayIcon;
    private Icon? _trayDrawingIcon;
    private MainViewModel? _mainViewModel;
    private MainWindow? _mainWindow;
    private bool _mainWindowShown;
    private bool _isExiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        base.OnStartup(e);

        try
        {
            StartupLogger.Log($"OnStartup entered (PID={Environment.ProcessId}).");

            _singleInstanceGuard = new SingleInstanceGuard();
            if (!_singleInstanceGuard.IsPrimaryInstance)
            {
                StartupLogger.Log("Secondary launch detected; requesting primary instance window activation.");
                bool acknowledged = _singleInstanceGuard.TrySignalPrimaryAndWaitForAck(TimeSpan.FromMilliseconds(900));
                if (acknowledged)
                {
                    StartupLogger.Log("Primary instance acknowledged window activation; exiting secondary process.");
                    _singleInstanceGuard.Dispose();
                    _singleInstanceGuard = null;
                    Shutdown(0);
                    return;
                }

                StartupLogger.Log(
                    "Primary instance did not acknowledge activation within 900ms; terminating unresponsive zombie instances and continuing startup.");
                TerminateUnresponsiveSiblingInstances();
                _singleInstanceGuard.Dispose();
                _singleInstanceGuard = new SingleInstanceGuard();
            }

            bool hidTraceEnabled = e.Args.Any(a => string.Equals(a, "--hid-trace", StringComparison.OrdinalIgnoreCase));
            StartupLogger.Log($"SingleInstance resolved (IsPrimary={_singleInstanceGuard.IsPrimaryInstance}, HidTrace={hidTraceEnabled}).");

            _serviceProvider = BuildServiceProvider(hidTraceEnabled);
            _mainViewModel = _serviceProvider.GetRequiredService<MainViewModel>();
            _mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = _mainWindow;

            ApplyDarkThemeSafe();

            _mainViewModel.RequestShowWindow += OnRequestShowWindow;
            _mainViewModel.RequestExitApplication += OnRequestExitApplication;

            _singleInstanceGuard.StartListening(ActivateWindowFromListenerThread);

            // Show and foreground-activate the main window immediately before any async hardware/audio/tray work.
            BringWindowToFrontAndConfirm();
            _mainWindowShown = true;
            StartupLogger.Log("MainWindow shown and activated.");

            InitializeTrayIconSafe();

            Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                new Action(() => _ = RunPostShowInitializationAsync()));
        }
        catch (Exception ex)
        {
            StartupLogger.LogException("OnStartup", ex);
            ShowFatalStartupDialog("Ungenuity failed to start", ex);

            if (!_mainWindowShown)
            {
                CleanupWithoutBlocking();
                Shutdown(1);
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;

        CleanupWithoutBlocking();
        base.OnExit(e);
    }

    private static ServiceProvider BuildServiceProvider(bool hidTraceEnabled = false)
    {
        var services = new ServiceCollection();

        // Hardware drivers, trace logger & registry (never perform synchronous HID enumeration on the UI thread)
        services.AddSingleton<IHidTraceLogger>(_ => new FileHidTraceLogger(enabled: hidTraceEnabled));
        services.AddSingleton(sp => new Cloud3WiredDriver(sp.GetRequiredService<IHidTraceLogger>()));
        services.AddSingleton(sp =>
        {
            var registry = HeadsetDriverRegistry.CreateDefault(sp.GetRequiredService<IHidTraceLogger>());
            registry.Register(
                Cloud3WiredPacketBuilder.VendorId,
                Cloud3WiredPacketBuilder.ProductId,
                Cloud3WiredDriver.DefaultDisplayName,
                Cloud3WiredDriver.SupportedCapabilities,
                () => sp.GetRequiredService<Cloud3WiredDriver>(),
                priority: 0);
            return registry;
        });
        services.AddSingleton<IHeadsetDriver>(sp =>
            sp.GetRequiredService<HeadsetDriverRegistry>()
                .CreateDriver(Cloud3WiredPacketBuilder.VendorId, Cloud3WiredPacketBuilder.ProductId));
        services.AddSingleton<IHeadsetDriverDiscovery>(sp => sp.GetRequiredService<HeadsetDriverRegistry>());

        // Audio DSP, spatial sound, endpoints, diagnostics & profiles
        services.AddSingleton<EqualizerApoConfigWriter>();
        services.AddSingleton<IDspConfigWriter>(sp => sp.GetRequiredService<EqualizerApoConfigWriter>());
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<SpatialAudioService>(sp => new SpatialAudioService(sp.GetRequiredService<IProcessRunner>()));
        services.AddSingleton<ISpatialAudioService>(sp => sp.GetRequiredService<SpatialAudioService>());
        services.AddSingleton<AudioPrerequisitesChecker>(sp => new AudioPrerequisitesChecker(
            sp.GetRequiredService<EqualizerApoConfigWriter>(),
            sp.GetRequiredService<SpatialAudioService>()));
        services.AddSingleton<IAudioPrerequisitesChecker>(sp => sp.GetRequiredService<AudioPrerequisitesChecker>());
        services.AddSingleton<WindowsAudioEndpointService>();
        services.AddSingleton<IAudioEndpointService>(sp => sp.GetRequiredService<WindowsAudioEndpointService>());
        services.AddSingleton<WindowsRawInputShortcutService>();
        services.AddSingleton<IGlobalShortcutService>(sp => sp.GetRequiredService<WindowsRawInputShortcutService>());
        services.AddSingleton<WindowsShortcutAudioCueService>();
        services.AddSingleton<IShortcutAudioCueService>(sp => sp.GetRequiredService<WindowsShortcutAudioCueService>());
        services.AddSingleton<IAppSettingsStore>(_ => new JsonAppSettingsStore());
        services.AddSingleton<JsonProfileStore>();
        services.AddSingleton<IProfileStore>(sp => sp.GetRequiredService<JsonProfileStore>());

        // App services
        services.AddSingleton<WindowsStartupService>();
        services.AddSingleton<IUiDispatcher, WpfDispatcherService>();
        services.AddSingleton<IPlatformShellService>(sp => new WpfPlatformShellService(
            sp.GetRequiredService<WindowsStartupService>(),
            sp.GetRequiredService<IUiDispatcher>()));
        services.AddSingleton<IPeakMeterTimer, WpfPeakMeterTimer>();
        services.AddSingleton<IFileDialogService, WpfFileDialogService>();
        services.AddSingleton<IProfileApplierService>(sp => new ProfileApplierService(
            sp.GetRequiredService<IDspConfigWriter>(),
            sp.GetRequiredService<ISpatialAudioService>(),
            sp.GetRequiredService<IAudioPrerequisitesChecker>()));

        // ViewModels & MainWindow
        services.AddSingleton<AudioEqViewModel>();
        services.AddSingleton<SpatialAudioViewModel>();
        services.AddSingleton<MicrophoneViewModel>();
        services.AddSingleton<DeviceDiagnosticsViewModel>(sp => new DeviceDiagnosticsViewModel(
            sp.GetRequiredService<IAudioPrerequisitesChecker>(),
            sp.GetRequiredService<IDspConfigWriter>(),
            sp.GetRequiredService<IPlatformShellService>(),
            sp.GetRequiredService<IProfileApplierService>(),
            sp.GetRequiredService<IUiDispatcher>(),
            fileDialogService: sp.GetRequiredService<IFileDialogService>(),
            hidTraceLogger: sp.GetRequiredService<IHidTraceLogger>(),
            appSettingsStore: sp.GetRequiredService<IAppSettingsStore>()));
        services.AddSingleton<MainViewModel>(sp => new MainViewModel(
            sp.GetRequiredService<IHeadsetDriver>(),
            sp.GetRequiredService<IProfileStore>(),
            sp.GetRequiredService<IAudioEndpointService>(),
            sp.GetRequiredService<IProfileApplierService>(),
            sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<AudioEqViewModel>(),
            sp.GetRequiredService<SpatialAudioViewModel>(),
            sp.GetRequiredService<MicrophoneViewModel>(),
            sp.GetRequiredService<DeviceDiagnosticsViewModel>(),
            driverDiscovery: sp.GetRequiredService<IHeadsetDriverDiscovery>(),
            platformShell: sp.GetRequiredService<IPlatformShellService>(),
            appSettingsStore: sp.GetRequiredService<IAppSettingsStore>(),
            globalShortcutService: sp.GetRequiredService<IGlobalShortcutService>(),
            shortcutAudioCueService: sp.GetRequiredService<IShortcutAudioCueService>()));
        services.AddSingleton<SoundEqPage>();
        services.AddSingleton<MicrophonePage>();
        services.AddSingleton<HeadsetSidetonePage>();
        services.AddSingleton<SettingsSetupPage>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider();
    }

    private static void TerminateUnresponsiveSiblingInstances()
    {
        try
        {
            int currentPid = Environment.ProcessId;
            string processName = Process.GetCurrentProcess().ProcessName;
            foreach (Process sibling in Process.GetProcessesByName(processName))
            {
                using (sibling)
                {
                    if (sibling.Id == currentPid)
                    {
                        continue;
                    }

                    if (sibling.MainWindowHandle == IntPtr.Zero)
                    {
                        StartupLogger.Log($"Terminating unresponsive sibling process PID={sibling.Id}.");
                        sibling.Kill(entireProcessTree: false);
                        sibling.WaitForExit(500);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            StartupLogger.LogException("TerminateUnresponsiveSiblingInstances", ex);
        }
    }

    private void ApplyDarkThemeSafe()
    {
        try
        {
            ApplicationThemeManager.Apply(
                ApplicationTheme.Dark,
                WindowBackdropType.None,
                updateAccent: false);
        }
        catch (Exception ex)
        {
            StartupLogger.LogException("ApplyDarkTheme", ex);
        }
    }

    private void InitializeTrayIconSafe()
    {
        try
        {
            _trayIcon = (TaskbarIcon)FindResource("TrayIcon");
            _trayIcon.DataContext = _mainViewModel;
            _trayDrawingIcon = TrayIconFactory.CreateTrayIcon();
            _trayIcon.Icon = _trayDrawingIcon;
        }
        catch (Exception ex)
        {
            StartupLogger.LogException("InitializeTrayIcon", ex);
            SurfaceStartupBanner("System Tray Warning", $"System tray icon could not be initialized: {ex.Message}");
        }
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
            StartupLogger.Log("PostShowInitialization completed.");
        }
        catch (OperationCanceledException ex)
        {
            StartupLogger.LogException("PostShowInitializationTimeout", ex);
            SurfaceStartupBanner(
                "Initialization Timed Out",
                "Background headset or audio initialization took longer than expected. You can reconnect from Headset & Sidetone.");
        }
        catch (Exception ex)
        {
            StartupLogger.LogException("PostShowInitialization", ex);
            SurfaceStartupBanner("Initialization Warning", ex.Message);
        }
    }

    private void SurfaceStartupBanner(string title, string message)
    {
        if (_mainViewModel is null || _isExiting)
        {
            return;
        }

        _mainViewModel.StatusBannerTitle = title;
        _mainViewModel.StatusBannerMessage = message;
        _mainViewModel.IsStatusBannerError = true;
        _mainViewModel.IsStatusBannerOpen = true;
    }

    private bool ActivateWindowFromListenerThread()
    {
        try
        {
            if (_isExiting || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
                return false;
            }

            var gate = new object();
            bool completed = false;
            bool confirmed = false;

            _ = Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    confirmed = BringWindowToFrontAndConfirm();
                }
                finally
                {
                    lock (gate)
                    {
                        completed = true;
                        Monitor.PulseAll(gate);
                    }
                }
            });

            lock (gate)
            {
                if (!completed)
                {
                    Monitor.Wait(gate, TimeSpan.FromMilliseconds(600));
                }

                return completed && confirmed;
            }
        }
        catch
        {
            return false;
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        StartupLogger.LogException("DispatcherUnhandledException", e.Exception);

        if (!_mainWindowShown || _mainWindow is null || !_mainWindow.IsVisible)
        {
            e.Handled = true;
            ShowFatalStartupDialog("Ungenuity encountered an unexpected UI error", e.Exception);
            CleanupWithoutBlocking();
            Shutdown(1);
            return;
        }

        ShowFatalStartupDialog("Ungenuity encountered an unexpected error", e.Exception);
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            StartupLogger.LogException("AppDomainUnhandledException", ex);
            if (e.IsTerminating)
            {
                ShowFatalStartupDialog("Ungenuity encountered a fatal background error", ex);
            }
        }
        else
        {
            StartupLogger.Log($"AppDomainUnhandledException: {e.ExceptionObject}");
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        StartupLogger.LogException("UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    private static void ShowFatalStartupDialog(string heading, Exception ex)
    {
        try
        {
            MessageBox.Show(
                $"{heading}:\n\n{ex.Message}\n\nDetails were logged to:\n{StartupLogger.DefaultLogPath}",
                "Ungenuity Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // Ignore dialog errors if message loop is already tearing down.
        }
    }

    private void OnRequestShowWindow(object? sender, EventArgs e) =>
        BringWindowToFrontAndConfirm();

    private async void OnRequestExitApplication(object? sender, EventArgs e) =>
        await ExitApplicationAsync();

    private bool BringWindowToFrontAndConfirm()
    {
        if (_mainWindow is null || _isExiting)
        {
            return false;
        }

        _mainWindow.ShowInTaskbar = true;

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        // Toggle Topmost briefly to reliably bring the window past Windows foreground focus lock.
        bool previousTopmost = _mainWindow.Topmost;
        _mainWindow.Topmost = true;
        _mainWindow.Activate();
        _mainWindow.Topmost = previousTopmost;
        _mainWindow.Focus();

        return _mainWindow.IsVisible;
    }

    private async Task ExitApplicationAsync()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        DetachEventHandlers();
        DisposeTrayResources();

        if (_mainWindow is not null)
        {
            _mainWindow.AllowClose = true;
            _mainWindow.Close();
            _mainWindow = null;
        }

        if (_serviceProvider is not null)
        {
            ServiceProvider provider = _serviceProvider;
            _serviceProvider = null;
            await provider.DisposeAsync();
        }

        _singleInstanceGuard?.Dispose();
        _singleInstanceGuard = null;

        Shutdown(0);
    }

    private void CleanupWithoutBlocking()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        DetachEventHandlers();
        DisposeTrayResources();
        _mainViewModel?.Dispose();
        _mainViewModel = null;

        if (_serviceProvider is not null)
        {
            ServiceProvider provider = _serviceProvider;
            _serviceProvider = null;
            _ = Task.Run(async () =>
            {
                try
                {
                    await provider.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    StartupLogger.LogException("ServiceProviderDisposeAsync", ex);
                }
            });
        }

        _singleInstanceGuard?.Dispose();
        _singleInstanceGuard = null;
    }

    private void DetachEventHandlers()
    {
        if (_mainViewModel is not null)
        {
            _mainViewModel.RequestShowWindow -= OnRequestShowWindow;
            _mainViewModel.RequestExitApplication -= OnRequestExitApplication;
        }
    }

    private void DisposeTrayResources()
    {
        if (_trayIcon is not null)
        {
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        if (_trayDrawingIcon is not null)
        {
            _trayDrawingIcon.Dispose();
            _trayDrawingIcon = null;
        }
    }
}
