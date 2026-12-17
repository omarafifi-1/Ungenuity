using System.Buffers.Binary;
using Microsoft.Win32;
using Ungenuity.App.Avalonia.Services;
using Ungenuity.App.Services;
using Ungenuity.Presentation.Services;

namespace Ungenuity.Tests;

public sealed class SingleInstanceCoordinatorTests : IDisposable
{
    private readonly string _shortTempDir = Path.Combine(
        Path.GetTempPath(),
        $"ug_{Guid.NewGuid():N}"[..12]);

    private readonly string _testStartupSubKey = $@"Software\UngenuityTests\AvaloniaStartup_{Guid.NewGuid():N}";

    public void Dispose()
    {
        if (Directory.Exists(_shortTempDir))
        {
            Directory.Delete(_shortTempDir, recursive: true);
        }

        if (OperatingSystem.IsWindows())
        {
            Registry.CurrentUser.DeleteSubKeyTree(_testStartupSubKey, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public async Task WindowsBackend_SecondInstanceDetected_SignalsPrimaryThroughUiDispatcher_AndDisposesCleanly()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string channel = $"UngenuityTest.Win.{Guid.NewGuid():N}";
        using var primary = SingleInstanceCoordinator.AcquireWindows(channel);
        Assert.True(primary.IsPrimaryInstance);

        using var secondarySameThread = SingleInstanceCoordinator.AcquireWindows(channel);
        Assert.False(secondarySameThread.IsPrimaryInstance);

        bool secondaryBackgroundIsPrimary = await Task.Run(() =>
        {
            using var bg = SingleInstanceCoordinator.AcquireWindows(channel);
            return bg.IsPrimaryInstance;
        });
        Assert.False(secondaryBackgroundIsPrimary);

        var uiDispatcher = new RecordingUiDispatcher();
        using var activatedSignal = new ManualResetEventSlim(false);
        primary.StartListening(uiDispatcher, () => activatedSignal.Set());

        bool signaled = secondarySameThread.TrySignalPrimary(TimeSpan.FromSeconds(2));
        Assert.True(signaled);
        Assert.True(activatedSignal.Wait(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, uiDispatcher.InvokeCount);

        secondarySameThread.Dispose();
        primary.Dispose();

        using var reacquired = SingleInstanceCoordinator.AcquireWindows(channel);
        Assert.True(reacquired.IsPrimaryInstance);
    }

    [Fact]
    public void UnixIpcBackend_SecondInstanceDetected_SignalsPrimaryThroughUiDispatcher_AndDisposesCleanly()
    {
        string channel = $"UngenuityTest.Unix.{Guid.NewGuid():N}";
        using var primary = SingleInstanceCoordinator.AcquireUnixIpc(channel, _shortTempDir);
        Assert.True(primary.IsPrimaryInstance);

        using var secondary = SingleInstanceCoordinator.AcquireUnixIpc(channel, _shortTempDir);
        Assert.False(secondary.IsPrimaryInstance);

        var uiDispatcher = new RecordingUiDispatcher();
        using var activatedSignal = new ManualResetEventSlim(false);
        primary.StartListening(uiDispatcher, () => activatedSignal.Set());

        bool signaled = secondary.TrySignalPrimary(TimeSpan.FromSeconds(2));
        Assert.True(signaled);
        Assert.True(activatedSignal.Wait(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, uiDispatcher.InvokeCount);

        secondary.Dispose();
        primary.Dispose();

        Assert.Empty(Directory.GetFiles(_shortTempDir, "*.sock"));

        using var reacquired = SingleInstanceCoordinator.AcquireUnixIpc(channel, _shortTempDir);
        Assert.True(reacquired.IsPrimaryInstance);
    }

    [Fact]
    public void Coordinator_DisposeIsIdempotent_AndPostDisposeCallsThrow()
    {
        string channel = $"UngenuityTest.Dispose.{Guid.NewGuid():N}";
        var coordinator = SingleInstanceCoordinator.AcquireUnixIpc(channel, _shortTempDir);
        Assert.True(coordinator.IsPrimaryInstance);

        coordinator.Dispose();
        coordinator.Dispose();

        Assert.Throws<ObjectDisposedException>(() => coordinator.TrySignalPrimary());
        Assert.Throws<ObjectDisposedException>(() => coordinator.StartListening(() => { }));
    }

    [Fact]
    public void AvaloniaPlatformShellService_ToggleStartup_WritesQuotedProcessPathAndCleansLegacyValue()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using (RegistryKey legacyKey = Registry.CurrentUser.CreateSubKey(_testStartupSubKey, writable: true))
        {
            legacyKey.SetValue(AvaloniaPlatformShellService.LegacyValueName, "\"C:\\Old\\CloudControl.exe\"", RegistryValueKind.String);
        }

        const string expectedPath = @"C:\Program Files\Ungenuity\Ungenuity.exe";
        var shell = new AvaloniaPlatformShellService(
            topLevelProvider: static () => null,
            enableWindowsStartup: true,
            executablePathOverride: expectedPath,
            runRegistrySubKeyOverride: _testStartupSubKey);

        Assert.True(shell.SupportsLaunchOnStartup);
        Assert.False(shell.IsLaunchOnStartupEnabled());

        shell.SetLaunchOnStartupEnabled(true);
        Assert.True(shell.IsLaunchOnStartupEnabled());

        using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(_testStartupSubKey, writable: false))
        {
            Assert.NotNull(key);
            Assert.Equal($"\"{expectedPath}\"", key.GetValue(AvaloniaPlatformShellService.ValueName));
            Assert.Null(key.GetValue(AvaloniaPlatformShellService.LegacyValueName));
        }

        shell.SetLaunchOnStartupEnabled(false);
        Assert.False(shell.IsLaunchOnStartupEnabled());

        var defaultShell = new AvaloniaPlatformShellService(topLevelProvider: static () => null);
        Assert.False(string.IsNullOrWhiteSpace(defaultShell.ExecutablePath));
        Assert.Equal(Environment.ProcessPath, defaultShell.ExecutablePath);
    }

    [Fact]
    public void AvaloniaPlatformShellService_UsesSameRunRegistryValueNameAsLegacyWpfStartupService_AndReplacesV111Entry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal(WindowsStartupService.RunRegistrySubKey, AvaloniaPlatformShellService.DefaultRunRegistrySubKey);
        Assert.Equal(WindowsStartupService.ValueName, AvaloniaPlatformShellService.ValueName);
        Assert.Equal("Ungenuity", AvaloniaPlatformShellService.ValueName);
        Assert.Equal(WindowsStartupService.LegacyValueName, AvaloniaPlatformShellService.LegacyValueName);

        var legacyWpfStartup = new WindowsStartupService(@"C:\Program Files\Ungenuity\Ungenuity.App.exe", _testStartupSubKey);
        legacyWpfStartup.SetEnabled(true);

        const string newExePath = @"C:\Program Files\Ungenuity\Ungenuity.exe";
        var avaloniaShell = new AvaloniaPlatformShellService(
            topLevelProvider: static () => null,
            enableWindowsStartup: true,
            executablePathOverride: newExePath,
            runRegistrySubKeyOverride: _testStartupSubKey);

        Assert.True(avaloniaShell.IsLaunchOnStartupEnabled());
        avaloniaShell.SetLaunchOnStartupEnabled(true);

        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_testStartupSubKey, writable: false);
        Assert.NotNull(key);
        Assert.Equal([AvaloniaPlatformShellService.ValueName], key.GetValueNames());
        Assert.Equal($"\"{newExePath}\"", key.GetValue(AvaloniaPlatformShellService.ValueName));
    }

    [Fact]
    public void BrandIconAssets_ContainExpectedMultiResolutionIcoAnd256Png()
    {
        string repoRoot = FindRepoRoot();
        string iconsDir = Path.Combine(repoRoot, "src", "Ungenuity.App.Avalonia", "Assets", "Icons");
        string icoPath = Path.Combine(iconsDir, "ungenuity.ico");
        string pngPath = Path.Combine(iconsDir, "ungenuity-256.png");

        Assert.True(File.Exists(icoPath), $"Missing {icoPath}");
        Assert.True(File.Exists(pngPath), $"Missing {pngPath}");

        byte[] icoBytes = File.ReadAllBytes(icoPath);
        Assert.True(icoBytes.Length >= 6 + 16 * 6);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(0, 2)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(2, 2)));
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(4, 2));
        Assert.Equal(6, count);

        var sizes = new HashSet<int>();
        for (int i = 0; i < count; i++)
        {
            int entryOffset = 6 + (i * 16);
            int width = icoBytes[entryOffset] == 0 ? 256 : icoBytes[entryOffset];
            int height = icoBytes[entryOffset + 1] == 0 ? 256 : icoBytes[entryOffset + 1];
            uint bytesInRes = BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.AsSpan(entryOffset + 8, 4));
            uint imageOffset = BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.AsSpan(entryOffset + 12, 4));

            Assert.Equal(width, height);
            Assert.True(bytesInRes > 0);
            Assert.True(imageOffset + bytesInRes <= (uint)icoBytes.Length);
            sizes.Add(width);
        }

        Assert.Equal([16, 24, 32, 48, 64, 256], sizes.OrderBy(s => s).ToArray());

        byte[] pngBytes = File.ReadAllBytes(pngPath);
        Assert.True(pngBytes.Length >= 24);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, pngBytes[..8]);
        Assert.Equal(256, BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(16, 4)));
        Assert.Equal(256, BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(20, 4)));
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

        throw new DirectoryNotFoundException("Could not locate Ungenuity.sln from test base directory.");
    }

    private sealed class RecordingUiDispatcher : IUiDispatcher
    {
        private int _invokeCount;
        public int InvokeCount => Volatile.Read(ref _invokeCount);

        public void Invoke(Action action)
        {
            Interlocked.Increment(ref _invokeCount);
            action();
        }

        public Task InvokeAsync(Action action)
        {
            Interlocked.Increment(ref _invokeCount);
            action();
            return Task.CompletedTask;
        }
    }
}
