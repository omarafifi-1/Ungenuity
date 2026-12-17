using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ungenuity.App;
using Ungenuity.App.Views.Pages;
using Ungenuity.Audio.Windows.Profiles;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;

namespace Ungenuity.Tests;

public sealed class UiLayoutAndThemeTests
{
    private static readonly Lazy<System.Windows.Threading.Dispatcher> SharedStaDispatcher = new(CreateStaDispatcher);

    [Fact]
    public void MainWindow_AndAllFourPages_RenderWithScrollbarAndNonBlackText()
    {
        string diagnostics = string.Empty;

        RunOnStaThread(() =>
        {
            EnsureWpfApplicationWithUngenuityTheme();

                var driver = new StubHeadsetDriver();
                var store = new StubProfileStore();
                var endpoints = new StubAudioEndpointService();
                var dsp = new StubDspWriter();
                var spatial = new StubSpatialService();
                var applier = new ProfileApplierService(dsp, spatial);
                var dispatcher = new StubDispatcherService();
                var prereqs = new StubPrerequisitesChecker();
                var startup = new StubStartupService();
                var timer = new StubPeakMeterTimer();

                var audioEq = new AudioEqViewModel(endpoints, applier, dispatcher, TimeSpan.Zero);
                var spatialVm = new SpatialAudioViewModel(new StubFileDialogService());
                var micVm = new MicrophoneViewModel(endpoints, applier, dispatcher, timer, TimeSpan.Zero);
                var diagVm = new DeviceDiagnosticsViewModel(prereqs, dsp, startup, applier, dispatcher, TimeSpan.Zero);
                using var mainVm = new MainViewModel(driver, store, endpoints, applier, dispatcher, audioEq, spatialVm, micVm, diagVm);
                mainVm.InitializeAsync().GetAwaiter().GetResult();

                var pages = new Dictionary<Type, UserControl>
                {
                    [typeof(SoundEqPage)] = new SoundEqPage(mainVm),
                    [typeof(MicrophonePage)] = new MicrophonePage(mainVm),
                    [typeof(HeadsetSidetonePage)] = new HeadsetSidetonePage(mainVm),
                    [typeof(SettingsSetupPage)] = new SettingsSetupPage(mainVm),
                };

                var sp = new StubServiceProvider(pages);
                var window = new MainWindow(mainVm, sp)
                {
                    Width = 1060,
                    Height = 700,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -32000,
                    Top = -32000,
                    ShowInTaskbar = false,
                };

                window.Show();
                PumpDispatcher();

                var nav = (NavigationView)window.FindName("RootNavigation");
                var presenter = FindVisualChild<NavigationViewContentPresenter>(nav);
                Assert.NotNull(presenter);

                var sb = new System.Text.StringBuilder();

                foreach ((double w, double h) in new[] { (1060.0, 700.0), (960.0, 640.0) })
                {
                    window.Width = w;
                    window.Height = h;
                    PumpDispatcher();

                    var titleBar = FindVisualChild<TitleBar>(window);
                    Assert.NotNull(titleBar);
                    var headerEl = titleBar.Header as FrameworkElement;
                    var trailingEl = titleBar.TrailingContent as FrameworkElement;
                    Assert.NotNull(headerEl);
                    Assert.NotNull(trailingEl);
                    Point hdrRight = headerEl.TranslatePoint(new Point(headerEl.ActualWidth, 0), titleBar);
                    Point trlLeft = trailingEl.TranslatePoint(new Point(0, 0), titleBar);
                    double middleGap = trlLeft.X - hdrRight.X;
                    double minExpectedGap = w >= 1060.0 ? 130.0 : 40.0;
                    Assert.True(middleGap >= minExpectedGap, $"TitleBar middle drag gap too small at {w}x{h}: {middleGap:F1}px (expected >= {minExpectedGap})");

                    var profileCombo = FindVisualChild<ComboBox>(trailingEl);
                    Assert.NotNull(profileCombo);
                    Assert.True(profileCombo.ActualWidth >= 195.0, $"Expected wider ComboBox (>=195px), got {profileCombo.ActualWidth:F1}px");
                    Assert.Equal(34.0, profileCombo.ActualHeight, 1.0);
                    Assert.Equal(VerticalAlignment.Center, profileCombo.VerticalContentAlignment);

                    var minButton = FindVisualChildren<TitleBarButton>(titleBar)
                        .FirstOrDefault(b => b.ButtonType == TitleBarButtonType.Minimize);
                    Assert.NotNull(minButton);
                    double comboCenterY = profileCombo.TranslatePoint(new Point(0, profileCombo.ActualHeight / 2.0), titleBar).Y;
                    double minBtnCenterY = minButton.TranslatePoint(new Point(0, minButton.ActualHeight / 2.0), titleBar).Y;
                    Assert.InRange(Math.Abs(minBtnCenterY - comboCenterY), 0.0, 1.5);

                    var overflowBtn = FindVisualChild<DropDownButton>(trailingEl);
                    Assert.NotNull(overflowBtn);
                    var overflowMenu = Assert.IsType<ContextMenu>(overflowBtn.Flyout);
                    Assert.Equal(5, overflowMenu.Items.OfType<System.Windows.Controls.MenuItem>().Count());

                    overflowMenu.PlacementTarget = overflowBtn;
                    overflowMenu.IsOpen = true;
                    PumpDispatcher();
                    try
                    {
                        AssertNoPureBlackTextOrIcons(overflowMenu, $"OverflowContextMenu {w}x{h}");
                        foreach (System.Windows.Controls.MenuItem mi in overflowMenu.Items.OfType<System.Windows.Controls.MenuItem>())
                        {
                            var icon = Assert.IsType<SymbolIcon>(mi.Icon);
                            var iconBrush = Assert.IsType<SolidColorBrush>(icon.Foreground);
                            Assert.Equal(Color.FromRgb(0xE5, 0xE7, 0xEB), iconBrush.Color);
                        }
                    }
                    finally
                    {
                        overflowMenu.IsOpen = false;
                        PumpDispatcher();
                    }

                    AssertNoPureBlackTextOrIcons(window, $"MainWindow {w}x{h}");

                    foreach (Type pageType in pages.Keys)
                    {
                        nav.Navigate(pageType);
                        PumpDispatcher();

                        var scrollViewer = FindVisualChild<ScrollViewer>(presenter);
                        Assert.NotNull(scrollViewer);
                        Assert.Equal(ScrollBarVisibility.Auto, scrollViewer.VerticalScrollBarVisibility);
                        Assert.Equal(ScrollBarVisibility.Disabled, scrollViewer.HorizontalScrollBarVisibility);

                        bool expectsScroll = pageType != typeof(HeadsetSidetonePage);
                        if (expectsScroll)
                        {
                            Assert.True(
                                scrollViewer.ScrollableHeight > 0,
                                $"Expected scrollable content on {pageType.Name} at {w}x{h}, but ScrollableHeight={scrollViewer.ScrollableHeight:F1} (Viewport={scrollViewer.ViewportHeight:F1}, Extent={scrollViewer.ExtentHeight:F1})");
                            Assert.Equal(Visibility.Visible, scrollViewer.ComputedVerticalScrollBarVisibility);
                        }

                        var page = (UserControl)presenter.Content;
                        AssertNoPureBlackTextOrIcons(page, pageType.Name);

                        if (pageType == typeof(HeadsetSidetonePage))
                        {
                            Assert.Empty(FindVisibleTextBlocks(page, "Wireless Battery Status"));
                            Assert.Empty(FindVisibleTextBlocks(page, "Auto Power-Off Timer"));
                            Assert.Empty(FindVisibleTextBlocks(page, "Voice Prompts"));
                            Assert.Empty(FindVisibleTextBlocks(page, "On-Device Hardware EQ"));
                        }

                        if (pageType == typeof(MicrophonePage))
                        {
                            Assert.Empty(FindVisibleTextBlocks(page, "Hardware Muted"));
                        }

                        sb.AppendLine($"{w}x{h} {pageType.Name}: Viewport={scrollViewer.ViewportHeight:F1}, Extent={scrollViewer.ExtentHeight:F1}, Scrollable={scrollViewer.ScrollableHeight:F1}, VBar={scrollViewer.ComputedVerticalScrollBarVisibility}");
                    }

                    Assert.Empty(FindVisibleTextBlocks(headerEl, "BETA"));
                    Assert.Empty(FindVisibleTextBlocks(headerEl, "Standby"));
                }

                diagnostics = sb.ToString();
                window.AllowClose = true;
                window.Close();
        }, () => diagnostics);
    }

    [Fact]
    public void MainWindow_AndWirelessHeadsetPage_RenderCompactHeaderAndCapabilityCardsAcrossStandbyAndConnected()
    {
        string diagnostics = string.Empty;

        RunOnStaThread(() =>
        {
            EnsureWpfApplicationWithUngenuityTheme();

                var driver = new StubWirelessDriver
                {
                    DisplayName = "HyperX Cloud III S Wireless",
                    ConnectionState = HeadsetConnectionState.Standby,
                };
                var store = new StubProfileStore();
                var endpoints = new StubAudioEndpointService();
                var dsp = new StubDspWriter();
                var spatial = new StubSpatialService();
                var applier = new ProfileApplierService(dsp, spatial);
                var dispatcher = new StubDispatcherService();
                var prereqs = new StubPrerequisitesChecker();
                var startup = new StubStartupService();
                var timer = new StubPeakMeterTimer();

                var audioEq = new AudioEqViewModel(endpoints, applier, dispatcher, TimeSpan.Zero);
                var spatialVm = new SpatialAudioViewModel(new StubFileDialogService());
                var micVm = new MicrophoneViewModel(endpoints, applier, dispatcher, timer, TimeSpan.Zero);
                var diagVm = new DeviceDiagnosticsViewModel(prereqs, dsp, startup, applier, dispatcher, TimeSpan.Zero);
                using var mainVm = new MainViewModel(driver, store, endpoints, applier, dispatcher, audioEq, spatialVm, micVm, diagVm);
                mainVm.InitializeAsync().GetAwaiter().GetResult();

                var pages = new Dictionary<Type, UserControl>
                {
                    [typeof(SoundEqPage)] = new SoundEqPage(mainVm),
                    [typeof(MicrophonePage)] = new MicrophonePage(mainVm),
                    [typeof(HeadsetSidetonePage)] = new HeadsetSidetonePage(mainVm),
                    [typeof(SettingsSetupPage)] = new SettingsSetupPage(mainVm),
                };

                var sp = new StubServiceProvider(pages);
                var window = new MainWindow(mainVm, sp)
                {
                    Width = 1060,
                    Height = 700,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -32000,
                    Top = -32000,
                    ShowInTaskbar = false,
                };

                window.Show();
                PumpDispatcher();

                var nav = (NavigationView)window.FindName("RootNavigation");
                var presenter = FindVisualChild<NavigationViewContentPresenter>(nav);
                Assert.NotNull(presenter);

                foreach (HeadsetConnectionState state in new[] { HeadsetConnectionState.Standby, HeadsetConnectionState.Connected })
                {
                    driver.SetState(state, batteryPercent: 87, isCharging: true, hwMicMuted: true);
                    PumpDispatcher();

                    foreach ((double w, double h) in new[] { (1060.0, 700.0), (960.0, 640.0) })
                    {
                        window.Width = w;
                        window.Height = h;
                        PumpDispatcher();

                        var titleBar = FindVisualChild<TitleBar>(window);
                        Assert.NotNull(titleBar);
                        var headerEl = titleBar.Header as FrameworkElement;
                        var trailingEl = titleBar.TrailingContent as FrameworkElement;
                        Assert.NotNull(headerEl);
                        Assert.NotNull(trailingEl);
                        Point hdrRight = headerEl.TranslatePoint(new Point(headerEl.ActualWidth, 0), titleBar);
                        Point trlLeft = trailingEl.TranslatePoint(new Point(0, 0), titleBar);
                        double middleGap = trlLeft.X - hdrRight.X;
                        double minExpectedGap = w >= 1060.0 ? 130.0 : 40.0;
                        Assert.True(middleGap >= minExpectedGap, $"Wireless TitleBar drag gap too small ({state}) at {w}x{h}: {middleGap:F1}px (expected >= {minExpectedGap})");

                        Assert.NotEmpty(FindVisibleTextBlocks(headerEl, "BETA"));
                        string expectedHeaderPill = state == HeadsetConnectionState.Standby ? "Standby" : "87%";
                        Assert.NotEmpty(FindVisibleTextBlocks(headerEl, expectedHeaderPill));

                        nav.Navigate(typeof(HeadsetSidetonePage));
                        PumpDispatcher();
                        var headsetPage = (UserControl)presenter.Content;
                        AssertNoPureBlackTextOrIcons(headsetPage, $"Wireless HeadsetSidetonePage ({state}) {w}x{h}");
                        Assert.NotEmpty(FindVisibleTextBlocks(headsetPage, "Wireless Battery Status"));
                        Assert.NotEmpty(FindVisibleTextBlocks(headsetPage, "Auto Power-Off Timer"));
                        Assert.NotEmpty(FindVisibleTextBlocks(headsetPage, "Voice Prompts"));
                        Assert.NotEmpty(FindVisibleTextBlocks(headsetPage, "On-Device Hardware EQ"));

                        nav.Navigate(typeof(MicrophonePage));
                        PumpDispatcher();
                        var micPage = (UserControl)presenter.Content;
                        AssertNoPureBlackTextOrIcons(micPage, $"Wireless MicrophonePage ({state}) {w}x{h}");

                        diagnostics += $"{state} {w}x{h}: middleGap={middleGap:F1}px\n";
                    }
                }

                window.AllowClose = true;
                window.Close();
        }, () => diagnostics);
    }

    private static void RunOnStaThread(Action action, Func<string> getDiagnostics)
    {
        Exception? threadEx = null;
        var done = new ManualResetEventSlim(false);
        SharedStaDispatcher.Value.BeginInvoke(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                done.Set();
            }
        });

        Assert.True(done.Wait(TimeSpan.FromSeconds(20)), "STA UI test timed out.");
        if (threadEx is not null)
        {
            throw new InvalidOperationException($"STA UI test failed:\n{getDiagnostics()}", threadEx);
        }
    }

    private static System.Windows.Threading.Dispatcher CreateStaDispatcher()
    {
        System.Windows.Threading.Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            ready.Set();
            System.Windows.Threading.Dispatcher.Run();
        })
        {
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }

    private static IEnumerable<System.Windows.Controls.TextBlock> FindVisibleTextBlocks(DependencyObject root, string exactText) =>
        FindVisualChildren<System.Windows.Controls.TextBlock>(root)
            .Where(tb => string.Equals(tb.Text, exactText, StringComparison.Ordinal) && IsEffectivelyVisible(tb));

    private static bool IsEffectivelyVisible(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
    }

    private static void AssertNoPureBlackTextOrIcons(DependencyObject root, string scope)
    {
        foreach (System.Windows.Controls.TextBlock tb in FindVisualChildren<System.Windows.Controls.TextBlock>(root))
        {
            if (tb.Foreground is SolidColorBrush brush)
            {
                if (brush.Color.R == 0 && brush.Color.G == 0 && brush.Color.B == 0 && brush.Color.A == 255)
                {
                    DependencyObject? vp = VisualTreeHelper.GetParent(tb);
                    DependencyObject? vpp = vp is not null ? VisualTreeHelper.GetParent(vp) : null;
                    DependencyObject? vppp = vpp is not null ? VisualTreeHelper.GetParent(vpp) : null;
                    string siFg = vpp is SymbolIcon si ? $"{si.Foreground} (TemplatedParent={si.TemplatedParent})" : "n/a";
                    string miFg = vppp is System.Windows.Controls.MenuItem mi ? $"{mi.Foreground}" : $"vppp={vppp?.GetType().Name}";
                    Assert.Fail($"Found pure black TextBlock '{tb.Text}' in {scope}. tb.Style={tb.Style?.TargetType?.Name}, vp={vp?.GetType().Name}, vpp={vpp?.GetType().Name}, siFg={siFg}, miFg={miFg}");
                }
            }
        }

        foreach (SymbolIcon icon in FindVisualChildren<SymbolIcon>(root))
        {
            if (icon.Foreground is SolidColorBrush brush)
            {
                Assert.False(
                    brush.Color.R == 0 && brush.Color.G == 0 && brush.Color.B == 0 && brush.Color.A == 255,
                    $"Found pure black SymbolIcon '{icon.Symbol}' in {scope}.");
            }
        }
    }

    private static void EnsureWpfApplicationWithUngenuityTheme()
    {
        if (Application.Current is null)
        {
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        }

        ResourceDictionary res = Application.Current!.Resources;
        bool hasTheme = res.MergedDictionaries.Any(d =>
            d.Source is not null &&
            d.Source.OriginalString.Contains("UngenuityTheme.xaml", StringComparison.OrdinalIgnoreCase));
        if (hasTheme)
        {
            return;
        }

        res.MergedDictionaries.Add(new ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Dark });
        res.MergedDictionaries.Add(new ControlsDictionary());
        res.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Ungenuity.App;component/Themes/UngenuityTheme.xaml", UriKind.Absolute),
        });

        var convNs = "Ungenuity.App.Converters";
        _ = convNs;
        res["BoolToVisibilityConverter"] = new Ungenuity.App.Converters.BoolToVisibilityConverter();
        res["InvertedBoolToVisibilityConverter"] = new Ungenuity.App.Converters.BoolToVisibilityConverter { Invert = true };
        res["BoolToInfoBarSeverityConverter"] = new Ungenuity.App.Converters.BoolToInfoBarSeverityConverter();
        res["BoolToConnectionBrushConverter"] = new Ungenuity.App.Converters.BoolToConnectionBrushConverter();
    }

    private static void PumpDispatcher()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject =>
        FindVisualChildren<T>(parent).FirstOrDefault();

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (T descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private sealed class StubServiceProvider(Dictionary<Type, UserControl> pages) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            pages.TryGetValue(serviceType, out UserControl? page) ? page : null;
    }

    private sealed class StubDispatcherService : IUiDispatcher
    {
        public void Invoke(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
    }

    private sealed class StubPeakMeterTimer : IPeakMeterTimer
    {
#pragma warning disable CS0067
        public event EventHandler? Tick;
#pragma warning restore CS0067
        public bool IsRunning { get; private set; }
        public void Start() => IsRunning = true;
        public void Stop() => IsRunning = false;
        public void Dispose() => IsRunning = false;
    }

    private sealed class StubFileDialogService : IFileDialogService
    {
        public Task<string?> PickWavFileAsync(string? initialDirectory = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class StubStartupService : IPlatformShellService
    {
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }
    }

    private sealed class StubPrerequisitesChecker : IAudioPrerequisitesChecker
    {
        public AudioDiagnosticStatus Check() => new(
            true, @"C:\Program Files\EqualizerAPO",
            true, true, @"C:\Program Files\EqualizerAPO\VSTPlugins\rnnoise_mono.dll",
            true, @"C:\Tools\SoundVolumeView.exe", []);
    }

    private sealed class StubAudioEndpointService : IAudioEndpointService
    {
#pragma warning disable CS0067
        public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;
        public event EventHandler? EndpointsChanged;
#pragma warning restore CS0067
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([new("pb", "Headphones (HyperX Cloud III)", true)]);
        public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([new("cap", "Microphone (HyperX Cloud III)", true)]);
        public Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken ct = default) =>
            Task.FromResult<AudioEndpointInfo?>(new("pb", "Headphones (HyperX Cloud III)", true));
        public Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken ct = default) =>
            Task.FromResult<AudioEndpointInfo?>(new("cap", "Microphone (HyperX Cloud III)", true));
        public Task<float> GetMasterVolumeAsync(string id, CancellationToken ct = default) => Task.FromResult(0.8f);
        public Task SetMasterVolumeAsync(string id, float scalar, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> GetMuteAsync(string id, CancellationToken ct = default) => Task.FromResult(false);
        public Task SetMuteAsync(string id, bool muted, CancellationToken ct = default) => Task.CompletedTask;
        public float GetPeakLevel(string id) => 0.1f;
        public float GetHeadsetMicPeakLevel() => 0.1f;
        public void Dispose() { }
    }

    private sealed class StubProfileStore : IProfileStore
    {
        private readonly IReadOnlyList<UserProfile> _profiles = JsonProfileStore.CreateDefaultProfiles();
        public Task<IReadOnlyList<UserProfile>> LoadAllAsync(CancellationToken ct = default) => Task.FromResult(_profiles);
        public Task<UserProfile?> LoadAsync(string id, CancellationToken ct = default) => Task.FromResult<UserProfile?>(null);
        public Task SaveAsync(UserProfile profile, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string?> GetActiveProfileIdAsync(CancellationToken ct = default) => Task.FromResult<string?>("flat");
        public Task SetActiveProfileIdAsync(string? id, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubDspWriter : IDspConfigWriter
    {
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint) { }
        public void EnsureMasterConfigIncludes() { }
        public Task ApplyEqAsync(EqProfile eq, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApplyPlaybackAsync(EqProfile eq, SpatialMode spatial = SpatialMode.Off, string? wav = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApplyMicDspAsync(MicDspSettings mic, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApplyProfileAsync(UserProfile profile, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubSpatialService : ISpatialAudioService
    {
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint) { }
        public Task<SpatialMode> GetActiveModeAsync(CancellationToken ct = default) => Task.FromResult(SpatialMode.Off);
        public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken ct = default) =>
            Task.FromResult(new SpatialSwitchResult(true, mode, ExitCode: 0));
        public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpatialMode>>([SpatialMode.Off, SpatialMode.DtsHeadphoneX, SpatialMode.WindowsSonic, SpatialMode.HeSuVi]);
    }

    private sealed class StubHeadsetDriver : IHeadsetDriver, ISidetoneControl
    {
        public string DisplayName => "HyperX Cloud III Wired";
        public HeadsetCapabilities Capabilities => HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;
        public HeadsetConnectionState ConnectionState => HeadsetConnectionState.Connected;
        public bool IsConnected => true;
#pragma warning disable CS0067
        public event EventHandler<bool>? ConnectionChanged;
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;
#pragma warning restore CS0067
        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> GetSidetoneEnabledAsync(CancellationToken ct = default) => Task.FromResult(false);
        public Task SetSidetoneEnabledAsync(bool enabled, CancellationToken ct = default) => Task.CompletedTask;
        public Task<int> GetSidetoneLevelAsync(CancellationToken ct = default) => Task.FromResult(50);
        public Task SetSidetoneLevelAsync(int level, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubWirelessDriver
        : IHeadsetDriver,
          ISidetoneControl,
          IBatteryMonitor,
          IAutoPowerOffControl,
          IVoicePromptControl,
          IHardwareMicMuteMonitor,
          IHardwareEqControl
    {
        public string DisplayName { get; set; } = "HyperX Cloud III S Wireless";
        public HeadsetCapabilities Capabilities =>
            HeadsetCapabilities.SidetoneToggle |
            HeadsetCapabilities.SidetoneLevel |
            HeadsetCapabilities.BatteryStatus |
            HeadsetCapabilities.AutoPowerOff |
            HeadsetCapabilities.VoicePrompts |
            HeadsetCapabilities.HardwareEq |
            HeadsetCapabilities.HardwareMicMuteEvents |
            HeadsetCapabilities.Experimental;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;
        public HeadsetConnectionState ConnectionState { get; set; } = HeadsetConnectionState.Standby;
        public bool IsConnected => ConnectionState == HeadsetConnectionState.Connected;
        public bool? IsHardwareMicMuted { get; private set; }
        private int _batteryPercent = 87;
        private bool _charging = true;

        public event EventHandler<bool>? ConnectionChanged;
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;
#pragma warning disable CS0067
        public event EventHandler<int>? BatteryLevelChanged;
#pragma warning restore CS0067
        public event EventHandler<BatteryStatus>? BatteryStatusChanged;
        public event EventHandler<bool>? HardwareMicMuteChanged;

        public void SetState(HeadsetConnectionState state, int batteryPercent, bool isCharging, bool hwMicMuted)
        {
            _batteryPercent = batteryPercent;
            _charging = isCharging;
            IsHardwareMicMuted = state == HeadsetConnectionState.Connected ? hwMicMuted : null;
            bool prevConnected = IsConnected;
            ConnectionState = state;
            if (prevConnected != IsConnected)
            {
                ConnectionChanged?.Invoke(this, IsConnected);
            }
            ConnectionStateChanged?.Invoke(this, state);
            if (state == HeadsetConnectionState.Connected)
            {
                BatteryStatusChanged?.Invoke(this, new BatteryStatus(batteryPercent, isCharging));
                HardwareMicMuteChanged?.Invoke(this, hwMicMuted);
            }
        }

        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> GetSidetoneEnabledAsync(CancellationToken ct = default) => Task.FromResult(false);
        public Task SetSidetoneEnabledAsync(bool enabled, CancellationToken ct = default) => Task.CompletedTask;
        public Task<int> GetSidetoneLevelAsync(CancellationToken ct = default) => Task.FromResult(50);
        public Task SetSidetoneLevelAsync(int level, CancellationToken ct = default) => Task.CompletedTask;
        public Task<int> GetBatteryPercentAsync(CancellationToken ct = default) => Task.FromResult(_batteryPercent);
        public Task<bool> IsChargingAsync(CancellationToken ct = default) => Task.FromResult(_charging);
        public Task<int> GetAutoPowerOffMinutesAsync(CancellationToken ct = default) => Task.FromResult(20);
        public Task SetAutoPowerOffMinutesAsync(int minutes, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> GetVoicePromptsEnabledAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task SetVoicePromptsEnabledAsync(bool enabled, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool?> GetHardwareEqEnabledAsync(CancellationToken ct = default) => Task.FromResult<bool?>(false);
        public Task SetHardwareEqEnabledAsync(bool enabled, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApplyHardwareEqAsync(EqProfile eqProfile, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
