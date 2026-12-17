using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;
using Ungenuity.App.Avalonia;
using Ungenuity.App.Avalonia.Controls;
using Ungenuity.App.Avalonia.ViewModels;
using Ungenuity.App.Avalonia.Views;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;
using AvaloniaApp = Ungenuity.App.Avalonia.App;

namespace Ungenuity.UiSnapshots;

internal static class Program
{
    private const int TargetWidth = 1280;
    private const int TargetHeight = 800;

    [STAThread]
    public static int Main(string[] args)
    {
        string repoRoot = FindRepoRoot();

        if (args.Any(a => string.Equals(a, "--generate-icons", StringComparison.OrdinalIgnoreCase)))
        {
            string? customIconsDir = args.Skip(1).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a));
            string iconsDir = !string.IsNullOrWhiteSpace(customIconsDir)
                ? Path.GetFullPath(customIconsDir)
                : Path.Combine(repoRoot, "src", "Ungenuity.App.Avalonia", "Assets", "Icons");

            GenerateBrandIcons(iconsDir);
            return 0;
        }

        string outputDir = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0])
            ? Path.GetFullPath(args[0])
            : Path.Combine(repoRoot, "artifacts", "ui-snapshots");

        Directory.CreateDirectory(outputDir);

        AppBuilder.Configure<AvaloniaApp>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false,
            })
            .SetupWithoutStarting();

        // Keep Pass A Design Gallery intact
        RenderGallerySnapshot(Path.Combine(outputDir, "design-gallery.png"), scale: 1.0);
        RenderGallerySnapshot(Path.Combine(outputDir, "design-gallery@1.5x.png"), scale: 1.5);

        // Pass B / Bento Dashboard Snapshots at 1.5x (1920x1200)
        RenderDashboardWireless(Path.Combine(outputDir, "dashboard-wireless.png"));
        RenderDashboardWired(Path.Combine(outputDir, "dashboard-wired.png"));
        RenderSoundEqActive(Path.Combine(outputDir, "sound-eq-active.png"));
        RenderSoundEqBypassed(Path.Combine(outputDir, "sound-eq-bypassed.png"));
        RenderHeadsetWireless(Path.Combine(outputDir, "headset-wireless.png"));
        RenderHeadsetWired(Path.Combine(outputDir, "headset-wired.png"));

        // Pass C Dedicated Editor Snapshots at 1.5x (1920x1200)
        RenderMicrophoneActive(Path.Combine(outputDir, "microphone-active.png"));
        RenderMicrophoneMuted(Path.Combine(outputDir, "microphone-muted.png"));
        RenderSpatialHeSuVi(Path.Combine(outputDir, "spatial-hesuvi.png"));
        RenderSettingsSetup(Path.Combine(outputDir, "settings-setup.png"));

        return 0;
    }

    private static void RenderGallerySnapshot(string outputPath, double scale)
    {
        var window = new Window
        {
            Width = TargetWidth,
            Height = TargetHeight,
            WindowDecorations = WindowDecorations.None,
            Background = null,
            Content = new DesignGalleryView
            {
                DataContext = new DesignGalleryViewModel(),
            },
        };

        CaptureWindow(window, outputPath, scale);
    }

    private static void RenderDashboardWireless(string outputPath)
    {
        var driver = new SnapshotHeadsetDriver(
            displayName: "HyperX Cloud III Wireless",
            capabilities: HeadsetCapabilities.SidetoneToggle |
                          HeadsetCapabilities.SidetoneLevel |
                          HeadsetCapabilities.BatteryStatus |
                          HeadsetCapabilities.AutoPowerOff |
                          HeadsetCapabilities.VoicePrompts |
                          HeadsetCapabilities.HardwareMicMuteEvents,
            sidetoneGainRange: SidetoneGainRange.DiscreteSteps0To5,
            batteryPercent: 82,
            isCharging: false,
            vendorId: 0x03F0,
            productId: 0x05B7);

        using MainViewModel mainVm = CreateInitializedViewModel(
            driver,
            activeProfileId: "competitive-fps",
            customizeProfile: p => p with
            {
                SidetoneEnabled = true,
                SidetoneLevelPercent = 60,
                AutoPowerOffMinutes = 20,
                VoicePromptsEnabled = true,
                SpatialMode = SpatialMode.DtsHeadphoneX,
                MicDspSettings = p.MicDspSettings with
                {
                    RnNoiseEnabled = true,
                },
            });

        mainVm.Microphone.MicVolumePercent = 84;
        mainVm.Microphone.MicPeakLevel = 42;
        mainVm.SelectedTabIndex = 0;

        RenderMainWindowSnapshot(mainVm, outputPath, scale: 1.5);
    }

    private static void RenderDashboardWired(string outputPath)
    {
        var driver = new SnapshotHeadsetDriver(
            displayName: "HyperX Cloud III Wired",
            capabilities: HeadsetCapabilities.SidetoneToggle |
                          HeadsetCapabilities.SidetoneLevel |
                          HeadsetCapabilities.HardwareMicMuteEvents,
            sidetoneGainRange: SidetoneGainRange.Symmetric6Db,
            batteryPercent: 0,
            isCharging: false,
            vendorId: 0x03F0,
            productId: 0x089D);

        using MainViewModel mainVm = CreateInitializedViewModel(
            driver,
            activeProfileId: "competitive-fps",
            customizeProfile: p => p with
            {
                SidetoneEnabled = true,
                SidetoneLevelPercent = 67, // -> +2.0 dB
                SpatialMode = SpatialMode.WindowsSonic,
            });

        mainVm.Microphone.MicVolumePercent = 78;
        mainVm.Microphone.MicPeakLevel = 38;
        mainVm.SelectedTabIndex = 0;

        RenderMainWindowSnapshot(mainVm, outputPath, scale: 1.5);
    }

    private static void RenderSoundEqActive(string outputPath)
    {
        var driver = new SnapshotHeadsetDriver(
            displayName: "HyperX Cloud III S Wireless",
            capabilities: HeadsetCapabilities.SidetoneToggle |
                          HeadsetCapabilities.SidetoneLevel |
                          HeadsetCapabilities.BatteryStatus |
                          HeadsetCapabilities.AutoPowerOff |
                          HeadsetCapabilities.VoicePrompts |
                          HeadsetCapabilities.HardwareEq |
                          HeadsetCapabilities.HardwareMicMuteEvents,
            sidetoneGainRange: SidetoneGainRange.Symmetric6Db,
            batteryPercent: 88,
            isCharging: false);

        using MainViewModel mainVm = CreateInitializedViewModel(
            driver,
            activeProfileId: "competitive-fps",
            customizeProfile: p => p with
            {
                SidetoneEnabled = true,
                SidetoneLevelPercent = 67,
                AutoPowerOffMinutes = 20,
                VoicePromptsEnabled = true,
                HardwareEqEnabled = false,
                EqBypassed = false,
            });

        // Adjust 4 kHz band so HasUnsavedChanges == true and the bottom Revert/Save bar is visible
        mainVm.AudioEq.Bands[7].GainDb = 5.0;
        mainVm.SelectedTabIndex = 1;

        RenderMainWindowSnapshot(mainVm, outputPath, scale: 1.5);
    }

    private static void RenderSoundEqBypassed(string outputPath)
    {
        var driver = new SnapshotHeadsetDriver(
            displayName: "HyperX Cloud III Wireless",
            capabilities: HeadsetCapabilities.SidetoneToggle |
                          HeadsetCapabilities.SidetoneLevel |
                          HeadsetCapabilities.BatteryStatus |
                          HeadsetCapabilities.AutoPowerOff |
                          HeadsetCapabilities.VoicePrompts |
                          HeadsetCapabilities.HardwareMicMuteEvents,
            sidetoneGainRange: SidetoneGainRange.DiscreteSteps0To5,
            batteryPercent: 76,
            isCharging: false);

        using MainViewModel mainVm = CreateInitializedViewModel(
            driver,
            activeProfileId: "competitive-fps",
            customizeProfile: p => p with
            {
                SidetoneEnabled = true,
                SidetoneLevelPercent = 60,
                AutoPowerOffMinutes = 20,
                VoicePromptsEnabled = true,
                EqBypassed = true,
            });

        mainVm.SelectedTabIndex = 1;

        RenderMainWindowSnapshot(mainVm, outputPath, scale: 1.5);
    }

    private static void RenderHeadsetWireless(string outputPath)
    {
        var driver = new SnapshotHeadsetDriver(
            displayName: "HyperX Cloud III Wireless",
            capabilities: HeadsetCapabilities.SidetoneToggle |
                          HeadsetCapabilities.SidetoneLevel |
                          HeadsetCapabilities.BatteryStatus |
                          HeadsetCapabilities.AutoPowerOff |
                          HeadsetCapabilities.VoicePrompts |
                          HeadsetCapabilities.HardwareMicMuteEvents,
            sidetoneGainRange: SidetoneGainRange.DiscreteSteps0To5,
            batteryPercent: 82,
            isCharging: false);

        using MainViewModel mainVm = CreateInitializedViewModel(
            driver,
            activeProfileId: "competitive-fps",
            customizeProfile: p => p with
            {
                SidetoneEnabled = true,
                SidetoneLevelPercent = 60,
                AutoPowerOffMinutes = 20,
                VoicePromptsEnabled = true,
            });

        mainVm.SelectedTabIndex = 4;

        RenderMainWindowSnapshot(mainVm, outputPath, scale: 1.5);
    }

    private static void RenderHeadsetWired(string outputPath)
    {
        var driver = new SnapshotHeadsetDriver(
            displayName: "HyperX Cloud III Wired",
            capabilities: HeadsetCapabilities.SidetoneToggle |
                          HeadsetCapabilities.SidetoneLevel |
                          HeadsetCapabilities.HardwareMicMuteEvents,
            sidetoneGainRange: SidetoneGainRange.Symmetric6Db,
            batteryPercent: 0,
            isCharging: false);

        using MainViewModel mainVm = CreateInitializedViewModel(
            driver,
            activeProfileId: "competitive-fps",
            customizeProfile: p => p with
            {
                SidetoneEnabled = true,
                SidetoneLevelPercent = 67, // -> +2.0 dB on -6..+6 dB bipolar range
            });

        mainVm.SelectedTabIndex = 4;

        RenderMainWindowSnapshot(mainVm, outputPath, scale: 1.5);
    }

    private static void RenderMicrophoneActive(string outputPath)
    {
        var driver = new SnapshotHeadsetDriver(
            displayName: "HyperX Cloud III Wireless",
            capabilities: HeadsetCapabilities.SidetoneToggle |
                          HeadsetCapabilities.SidetoneLevel |
                          HeadsetCapabilities.BatteryStatus |
                          HeadsetCapabilities.AutoPowerOff |
                          HeadsetCapabilities.VoicePrompts |
                          HeadsetCapabilities.HardwareMicMuteEvents,
            sidetoneGainRange: SidetoneGainRange.DiscreteSteps0To5,
            batteryPercent: 82,
            isCharging: false,
            vendorId: 0x03F0,
            productId: 0x05B7);

        using MainViewModel mainVm = CreateInitializedViewModel(
            driver,
            activeProfileId: "competitive-fps",
            customizeProfile: p => p with
            {
                MicDspSettings = new MicDspSettings(
                    RnNoiseEnabled: true,
                    RnnoiseChunkData: null,
                    HighPassEnabled: true,
                    HighPassHz: 90.0,
                    LowGainDb: 2.0,
                    MidGainDb: 1.5,
                    HighGainDb: 3.0,
                    GainDb: 1.0),
            });

        mainVm.Microphone.MicVolumePercent = 84;
        mainVm.SelectedTabIndex = 2;

        RenderMainWindowSnapshot(
            mainVm,
            outputPath,
            scale: 1.5,
            afterShown: () => mainVm.Microphone.MicPeakLevel = 90);
    }

    private static void RenderMicrophoneMuted(string outputPath)
    {
        var driver = new SnapshotHeadsetDriver(
            displayName: "HyperX Cloud III Wireless",
            capabilities: HeadsetCapabilities.SidetoneToggle |
                          HeadsetCapabilities.SidetoneLevel |
                          HeadsetCapabilities.BatteryStatus |
                          HeadsetCapabilities.AutoPowerOff |
                          HeadsetCapabilities.VoicePrompts |
                          HeadsetCapabilities.HardwareMicMuteEvents,
            sidetoneGainRange: SidetoneGainRange.DiscreteSteps0To5,
            batteryPercent: 82,
            isCharging: false,
            vendorId: 0x03F0,
            productId: 0x05B7);

        using MainViewModel mainVm = CreateInitializedViewModel(
            driver,
            activeProfileId: "competitive-fps",
            customizeProfile: p => p with
            {
                MicDspSettings = new MicDspSettings(
                    RnNoiseEnabled: true,
                    RnnoiseChunkData: null,
                    HighPassEnabled: true,
                    HighPassHz: 90.0,
                    LowGainDb: 0.0,
                    MidGainDb: 0.0,
                    HighGainDb: 0.0,
                    GainDb: 0.0),
            });

        mainVm.Microphone.MicVolumePercent = 84;
        mainVm.Microphone.IsHardwareMicMuted = true;
        mainVm.Microphone.MicPeakLevel = 0;
        mainVm.SelectedTabIndex = 2;

        RenderMainWindowSnapshot(mainVm, outputPath, scale: 1.5);
    }

    private static void RenderSpatialHeSuVi(string outputPath)
    {
        var driver = new SnapshotHeadsetDriver(
            displayName: "HyperX Cloud III S Wireless",
            capabilities: HeadsetCapabilities.SidetoneToggle |
                          HeadsetCapabilities.SidetoneLevel |
                          HeadsetCapabilities.BatteryStatus |
                          HeadsetCapabilities.AutoPowerOff |
                          HeadsetCapabilities.VoicePrompts |
                          HeadsetCapabilities.HardwareEq |
                          HeadsetCapabilities.HardwareMicMuteEvents,
            sidetoneGainRange: SidetoneGainRange.Symmetric6Db,
            batteryPercent: 88,
            isCharging: false,
            vendorId: 0x03F0,
            productId: 0x06BE);

        using MainViewModel mainVm = CreateInitializedViewModel(
            driver,
            activeProfileId: "competitive-fps",
            customizeProfile: p => p with
            {
                SpatialMode = SpatialMode.HeSuVi,
                HeSuViWavPath = @"C:\Program Files\EqualizerAPO\config\HeSuVi\hrir\atmos.wav",
            });

        mainVm.SelectedTabIndex = 3;

        RenderMainWindowSnapshot(mainVm, outputPath, scale: 1.5);
    }

    private static void RenderSettingsSetup(string outputPath)
    {
        var driver = new SnapshotHeadsetDriver(
            displayName: "HyperX Cloud III Wireless",
            capabilities: HeadsetCapabilities.SidetoneToggle |
                          HeadsetCapabilities.SidetoneLevel |
                          HeadsetCapabilities.BatteryStatus |
                          HeadsetCapabilities.AutoPowerOff |
                          HeadsetCapabilities.VoicePrompts |
                          HeadsetCapabilities.HardwareMicMuteEvents,
            sidetoneGainRange: SidetoneGainRange.DiscreteSteps0To5,
            batteryPercent: 82,
            isCharging: false,
            vendorId: 0x03F0,
            productId: 0x05B7);

        using MainViewModel mainVm = CreateInitializedViewModel(
            driver,
            activeProfileId: "competitive-fps",
            shellService: new SnapshotPlatformShellService(supportsLaunchOnStartup: true, launchOnStartupEnabled: true));

        mainVm.SelectedTabIndex = 5;

        RenderMainWindowSnapshot(mainVm, outputPath, scale: 1.5);
    }

    private static MainViewModel CreateInitializedViewModel(
        SnapshotHeadsetDriver driver,
        string activeProfileId,
        Func<UserProfile, UserProfile>? customizeProfile = null,
        IPlatformShellService? shellService = null)
    {
        var store = new SnapshotProfileStore(activeProfileId, customizeProfile);
        var endpoints = new SnapshotAudioEndpointService();
        var dsp = new SnapshotDspWriter();
        var spatial = new SnapshotSpatialService();
        var applier = new ProfileApplierService(dsp, spatial);
        var dispatcher = new SyncUiDispatcher();
        var prereqs = new SnapshotPrerequisitesChecker();
        var shell = shellService ?? new SnapshotPlatformShellService();
        var timer = new SnapshotPeakMeterTimer();

        var audioEq = new AudioEqViewModel(endpoints, applier, dispatcher, TimeSpan.Zero);
        var spatialVm = new SpatialAudioViewModel(new SnapshotFileDialogService());
        var micVm = new MicrophoneViewModel(endpoints, applier, dispatcher, timer, TimeSpan.Zero);
        var diagVm = new DeviceDiagnosticsViewModel(prereqs, dsp, shell, applier, dispatcher, TimeSpan.Zero);

        var mainVm = new MainViewModel(
            driver,
            store,
            endpoints,
            applier,
            dispatcher,
            audioEq,
            spatialVm,
            micVm,
            diagVm);

        mainVm.InitializeAsync().GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
        return mainVm;
    }

    private static void RenderMainWindowSnapshot(
        MainViewModel mainVm,
        string outputPath,
        double scale,
        Action? afterShown = null)
    {
        var window = new MainWindow(mainVm)
        {
            Width = TargetWidth,
            Height = TargetHeight,
            ExtendClientAreaToDecorationsHint = false,
            WindowDecorations = WindowDecorations.None,
            MinimizeToTrayOnClose = false,
        };

        CaptureWindow(window, outputPath, scale, afterShown);
    }

    private static void CaptureWindow(Window window, string outputPath, double scale, Action? afterShown = null)
    {
        window.Show();
        afterShown?.Invoke();
        window.SetRenderScaling(scale);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        using WriteableBitmap? frame = window.CaptureRenderedFrame();
        if (frame is null)
        {
            throw new InvalidOperationException($"Avalonia headless CaptureRenderedFrame() returned null for {outputPath}.");
        }

        frame.Save(outputPath, new PngBitmapEncoderOptions());
        Console.WriteLine($"Saved {outputPath} ({frame.PixelSize.Width}x{frame.PixelSize.Height}, scale {scale:0.##}x)");

        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void GenerateBrandIcons(string iconsDir)
    {
        Directory.CreateDirectory(iconsDir);

        AppBuilder.Configure<AvaloniaApp>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false,
            })
            .SetupWithoutStarting();

        int[] sizes = [16, 24, 32, 48, 64, 256];
        var pngFrames = new Dictionary<int, byte[]>(sizes.Length);

        foreach (int size in sizes)
        {
            var logo = new UngenuityLogo
            {
                Width = size,
                Height = size,
                Variant = UngenuityLogoVariant.AppIcon,
            };

            logo.Measure(new Size(size, size));
            logo.Arrange(new Rect(0, 0, size, size));

            using var bitmap = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
            bitmap.Render(logo);

            using var ms = new MemoryStream();
            bitmap.Save(ms, new PngBitmapEncoderOptions());
            pngFrames[size] = ms.ToArray();
        }

        string png256Path = Path.Combine(iconsDir, "ungenuity-256.png");
        File.WriteAllBytes(png256Path, pngFrames[256]);
        Console.WriteLine($"Generated {png256Path} ({pngFrames[256].Length} bytes)");

        string icoPath = Path.Combine(iconsDir, "ungenuity.ico");
        byte[] icoBytes = BuildMultiResolutionIco(sizes, pngFrames);
        File.WriteAllBytes(icoPath, icoBytes);
        Console.WriteLine($"Generated {icoPath} ({icoBytes.Length} bytes, {sizes.Length} frames)");
    }

    private static byte[] BuildMultiResolutionIco(int[] sizes, IReadOnlyDictionary<int, byte[]> pngFrames)
    {
        var payloads = new List<(int Size, byte[] Payload)>(sizes.Length);
        foreach (int size in sizes)
        {
            byte[] png = pngFrames[size];
            byte[] payload = size >= 256 ? png : ConvertPngToBgra32Dib(png, size);
            payloads.Add((size, payload));
        }

        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms);

        // ICONDIR (6 bytes)
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)payloads.Count);

        int offset = 6 + (16 * payloads.Count);
        foreach ((int size, byte[] payload) in payloads)
        {
            byte dim = size >= 256 ? (byte)0 : (byte)size;
            writer.Write(dim); // bWidth
            writer.Write(dim); // bHeight
            writer.Write((byte)0); // bColorCount
            writer.Write((byte)0); // bReserved
            writer.Write((ushort)1); // wPlanes
            writer.Write((ushort)32); // wBitCount
            writer.Write((uint)payload.Length); // dwBytesInRes
            writer.Write((uint)offset); // dwImageOffset
            offset += payload.Length;
        }

        foreach ((_, byte[] payload) in payloads)
        {
            writer.Write(payload);
        }

        writer.Flush();
        return ms.ToArray();
    }

    private static byte[] ConvertPngToBgra32Dib(byte[] pngBytes, int size)
    {
        using var decoded = SKBitmap.Decode(pngBytes)
            ?? throw new InvalidOperationException($"Failed to decode {size}x{size} icon PNG.");
        using var pixmap = decoded.PeekPixels()
            ?? throw new InvalidOperationException($"Failed to access pixels for {size}x{size} icon.");

        var unpremulInfo = new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        byte[] topDownBgra = new byte[size * size * 4];
        GCHandle handle = GCHandle.Alloc(topDownBgra, GCHandleType.Pinned);
        try
        {
            if (!pixmap.ReadPixels(unpremulInfo, handle.AddrOfPinnedObject(), size * 4, 0, 0))
            {
                throw new InvalidOperationException($"Failed to read BGRA pixels for {size}x{size} icon.");
            }
        }
        finally
        {
            handle.Free();
        }

        int xorStride = size * 4;
        int xorBytesLen = xorStride * size;
        int andStride = ((size + 31) / 32) * 4;
        int andBytesLen = andStride * size;

        byte[] dib = new byte[40 + xorBytesLen + andBytesLen];
        Span<byte> header = dib.AsSpan(0, 40);
        BinaryPrimitives.WriteInt32LittleEndian(header[0..4], 40); // biSize
        BinaryPrimitives.WriteInt32LittleEndian(header[4..8], size); // biWidth
        BinaryPrimitives.WriteInt32LittleEndian(header[8..12], size * 2); // biHeight (XOR + AND)
        BinaryPrimitives.WriteInt16LittleEndian(header[12..14], 1); // biPlanes
        BinaryPrimitives.WriteInt16LittleEndian(header[14..16], 32); // biBitCount
        BinaryPrimitives.WriteInt32LittleEndian(header[16..20], 0); // biCompression (BI_RGB)
        BinaryPrimitives.WriteInt32LittleEndian(header[20..24], xorBytesLen + andBytesLen); // biSizeImage

        int xorOffset = 40;
        int andOffset = 40 + xorBytesLen;

        for (int y = 0; y < size; y++)
        {
            int srcY = size - 1 - y; // DIB rows are bottom-up
            Buffer.BlockCopy(topDownBgra, srcY * xorStride, dib, xorOffset + (y * xorStride), xorStride);

            int andRowOffset = andOffset + (y * andStride);
            for (int x = 0; x < size; x++)
            {
                byte alpha = topDownBgra[(srcY * xorStride) + (x * 4) + 3];
                if (alpha == 0)
                {
                    dib[andRowOffset + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                }
            }
        }

        return dib;
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "Ungenuity.sln")))
            {
                return dir;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        return Directory.GetCurrentDirectory();
    }

    private sealed class SyncUiDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }

    private sealed class SnapshotPeakMeterTimer : IPeakMeterTimer
    {
#pragma warning disable CS0067
        public event EventHandler? Tick;
#pragma warning restore CS0067
        public bool IsRunning { get; private set; }
        public void Start() => IsRunning = true;
        public void Stop() => IsRunning = false;
        public void Dispose() => IsRunning = false;
    }

    private sealed class SnapshotFileDialogService : IFileDialogService
    {
        public Task<string?> PickWavFileAsync(string? initialDirectory = null, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
        public Task<string?> PickExecutableFileAsync(string executableFilterName, string? initialDirectory = null, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class SnapshotPlatformShellService(
        bool supportsLaunchOnStartup = false,
        bool launchOnStartupEnabled = false) : IPlatformShellService
    {
        private bool _enabled = launchOnStartupEnabled;
        public bool SupportsLaunchOnStartup => supportsLaunchOnStartup;
        public bool IsLaunchOnStartupEnabled() => _enabled;
        public void SetLaunchOnStartupEnabled(bool enabled) => _enabled = enabled;
    }

    private sealed class SnapshotPrerequisitesChecker : IAudioPrerequisitesChecker
    {
        public AudioDiagnosticStatus Check() => new(
            IsEqualizerApoInstalled: true,
            EqualizerApoInstallPath: @"C:\Program Files\EqualizerAPO",
            HasMasterConfigIncludes: true,
            IsRnNoisePluginInstalled: true,
            RnNoisePluginPath: @"C:\Program Files\EqualizerAPO\VSTPlugins\rnnoise_mono.dll",
            IsSoundVolumeViewAvailable: true,
            SoundVolumeViewPath: @"C:\Tools\SoundVolumeView.exe",
            Warnings: []);
    }

    private sealed class SnapshotProfileStore : IProfileStore
    {
        private readonly List<UserProfile> _profiles;
        private string? _activeId;

        public SnapshotProfileStore(string activeId, Func<UserProfile, UserProfile>? customizeProfile)
        {
            _activeId = activeId;
            _profiles = UserProfile.CreateDefaultProfiles()
                .Select(p => customizeProfile is not null && string.Equals(p.Id, activeId, StringComparison.OrdinalIgnoreCase)
                    ? customizeProfile(p)
                    : p)
                .ToList();
        }

        public Task<IReadOnlyList<UserProfile>> LoadAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<UserProfile>>(_profiles.ToList());

        public Task<UserProfile?> LoadAsync(string id, CancellationToken ct = default) =>
            Task.FromResult(_profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)));

        public Task SaveAsync(UserProfile profile, CancellationToken ct = default)
        {
            int idx = _profiles.FindIndex(p => string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _profiles[idx] = profile; else _profiles.Add(profile);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string id, CancellationToken ct = default)
        {
            _profiles.RemoveAll(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
            return Task.CompletedTask;
        }

        public Task<string?> GetActiveProfileIdAsync(CancellationToken ct = default) => Task.FromResult(_activeId);

        public Task SetActiveProfileIdAsync(string? id, CancellationToken ct = default)
        {
            _activeId = id;
            return Task.CompletedTask;
        }
    }

    private sealed class SnapshotAudioEndpointService : IAudioEndpointService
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
        public Task<float> GetMasterVolumeAsync(string id, CancellationToken ct = default) => Task.FromResult(0.72f);
        public Task SetMasterVolumeAsync(string id, float scalar, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> GetMuteAsync(string id, CancellationToken ct = default) => Task.FromResult(false);
        public Task SetMuteAsync(string id, bool muted, CancellationToken ct = default) => Task.CompletedTask;
        public float GetPeakLevel(string id) => 0.0f;
        public float GetHeadsetMicPeakLevel() => 0.0f;
        public void Dispose() { }
    }

    private sealed class SnapshotDspWriter : IDspConfigWriter
    {
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint) { }
        public void EnsureMasterConfigIncludes() { }
        public Task ApplyEqAsync(EqProfile eq, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApplyPlaybackAsync(EqProfile eq, SpatialMode spatial = SpatialMode.Off, string? wav = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApplyMicDspAsync(MicDspSettings mic, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApplyProfileAsync(UserProfile profile, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class SnapshotSpatialService : ISpatialAudioService
    {
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint) { }
        public Task<SpatialMode> GetActiveModeAsync(CancellationToken ct = default) => Task.FromResult(SpatialMode.Off);
        public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken ct = default) =>
            Task.FromResult(new SpatialSwitchResult(true, mode, ExitCode: 0));
        public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpatialMode>>([SpatialMode.Off, SpatialMode.DtsHeadphoneX, SpatialMode.WindowsSonic, SpatialMode.HeSuVi]);
    }

    private sealed class SnapshotHeadsetDriver(
        string displayName,
        HeadsetCapabilities capabilities,
        SidetoneGainRange sidetoneGainRange,
        int batteryPercent,
        bool isCharging,
        ushort? vendorId = 0x03F0,
        ushort? productId = 0x05B7)
        : IHeadsetDriver,
          ISidetoneControl,
          IBatteryMonitor,
          IAutoPowerOffControl,
          IVoicePromptControl,
          IHardwareMicMuteMonitor,
          IHardwareEqControl
    {
        public string DisplayName { get; } = displayName;
        public HeadsetCapabilities Capabilities { get; } = capabilities;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;
        public HeadsetConnectionState ConnectionState => HeadsetConnectionState.Connected;
        public bool IsConnected => true;
        public ushort? VendorId { get; } = vendorId;
        public ushort? ProductId { get; } = productId;
        public SidetoneGainRange SidetoneGainRange { get; } = sidetoneGainRange;
        public bool? IsHardwareMicMuted => false;

#pragma warning disable CS0067
        public event EventHandler<bool>? ConnectionChanged;
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;
        public event EventHandler<int>? BatteryLevelChanged;
        public event EventHandler<BatteryStatus>? BatteryStatusChanged;
        public event EventHandler<bool>? HardwareMicMuteChanged;
#pragma warning restore CS0067

        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> GetSidetoneEnabledAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task SetSidetoneEnabledAsync(bool enabled, CancellationToken ct = default) => Task.CompletedTask;
        public Task<int> GetSidetoneLevelAsync(CancellationToken ct = default) => Task.FromResult(60);
        public Task SetSidetoneLevelAsync(int level, CancellationToken ct = default) => Task.CompletedTask;
        public Task<int> GetBatteryPercentAsync(CancellationToken ct = default) => Task.FromResult(batteryPercent);
        public Task<bool> IsChargingAsync(CancellationToken ct = default) => Task.FromResult(isCharging);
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
