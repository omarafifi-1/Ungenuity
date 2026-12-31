using Avalonia;
using Avalonia.Controls;
using Ungenuity.App.Avalonia.Services;

namespace Ungenuity.Tests;

public sealed class WindowChromeStateTests
{
    [Fact]
    public void ResolveCornerRadius_LinuxNormalTransparent_ReturnsRoundedCornerRadius()
    {
        CornerRadius radius = WindowChromeState.ResolveCornerRadius(
            isLinux: true,
            WindowState.Normal,
            WindowTransparencyLevel.Transparent);

        Assert.Equal(new CornerRadius(WindowChromeState.LinuxRoundedCornerRadius), radius);
    }

    [Theory]
    [InlineData(WindowState.Maximized)]
    [InlineData(WindowState.FullScreen)]
    [InlineData(WindowState.Minimized)]
    public void ResolveCornerRadius_LinuxNonNormalState_ReturnsZero(WindowState windowState)
    {
        CornerRadius radius = WindowChromeState.ResolveCornerRadius(
            isLinux: true,
            windowState,
            WindowTransparencyLevel.Transparent);

        Assert.Equal(new CornerRadius(0), radius);
    }

    [Fact]
    public void ResolveCornerRadius_LinuxNonTransparent_ReturnsZero()
    {
        Assert.Equal(
            new CornerRadius(0),
            WindowChromeState.ResolveCornerRadius(isLinux: true, WindowState.Normal, WindowTransparencyLevel.None));

        Assert.Equal(
            new CornerRadius(0),
            WindowChromeState.ResolveCornerRadius(isLinux: true, WindowState.Normal, WindowTransparencyLevel.Blur));
    }

    [Theory]
    [InlineData(WindowState.Normal)]
    [InlineData(WindowState.Maximized)]
    [InlineData(WindowState.FullScreen)]
    public void ResolveCornerRadius_NonLinux_ReturnsZero(WindowState windowState)
    {
        CornerRadius radius = WindowChromeState.ResolveCornerRadius(
            isLinux: false,
            windowState,
            WindowTransparencyLevel.Transparent);

        Assert.Equal(new CornerRadius(0), radius);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ResolveLayout_LinuxNormalTransparent_EnablesRoundedOverlayAndInsetsRoot(bool canResize)
    {
        WindowChromeLayout layout = WindowChromeState.ResolveLayout(
            isLinux: true,
            WindowState.Normal,
            WindowTransparencyLevel.Transparent,
            offScreenMargin: new Thickness(8),
            canResize: canResize);

        Assert.Equal(new CornerRadius(WindowChromeState.LinuxRoundedCornerRadius), layout.CornerRadius);
        Assert.Equal(new Thickness(0), layout.RootBorderThickness);
        Assert.Equal(new Thickness(1), layout.RootPadding);
        Assert.True(layout.ShowRoundedOutlineOverlay);
        Assert.Equal(canResize, layout.ShowLinuxResizeGrips);
    }

    [Fact]
    public void ResolveLayout_LinuxMaximizedAndFullScreen_AreFlushWithoutOutlineOrResizeGrips()
    {
        var offScreenMargin = new Thickness(7, 8, 9, 10);

        WindowChromeLayout maximized = WindowChromeState.ResolveLayout(
            isLinux: true,
            WindowState.Maximized,
            WindowTransparencyLevel.Transparent,
            offScreenMargin,
            canResize: true);

        Assert.Equal(new CornerRadius(0), maximized.CornerRadius);
        Assert.Equal(new Thickness(0), maximized.RootBorderThickness);
        Assert.Equal(offScreenMargin, maximized.RootPadding);
        Assert.False(maximized.ShowRoundedOutlineOverlay);
        Assert.False(maximized.ShowLinuxResizeGrips);

        WindowChromeLayout fullScreen = WindowChromeState.ResolveLayout(
            isLinux: true,
            WindowState.FullScreen,
            WindowTransparencyLevel.Transparent,
            offScreenMargin,
            canResize: true);

        Assert.Equal(new CornerRadius(0), fullScreen.CornerRadius);
        Assert.Equal(new Thickness(0), fullScreen.RootBorderThickness);
        Assert.Equal(new Thickness(0), fullScreen.RootPadding);
        Assert.False(fullScreen.ShowRoundedOutlineOverlay);
        Assert.False(fullScreen.ShowLinuxResizeGrips);
    }

    [Fact]
    public void ResolveLayout_LinuxNormalNonTransparent_UsesSquareBorderWithoutOverlay()
    {
        WindowChromeLayout noneLevel = WindowChromeState.ResolveLayout(
            isLinux: true,
            WindowState.Normal,
            WindowTransparencyLevel.None,
            offScreenMargin: new Thickness(0),
            canResize: true);

        Assert.Equal(new CornerRadius(0), noneLevel.CornerRadius);
        Assert.Equal(new Thickness(1), noneLevel.RootBorderThickness);
        Assert.Equal(new Thickness(0), noneLevel.RootPadding);
        Assert.False(noneLevel.ShowRoundedOutlineOverlay);
        Assert.True(noneLevel.ShowLinuxResizeGrips);

        WindowChromeLayout blurLevel = WindowChromeState.ResolveLayout(
            isLinux: true,
            WindowState.Normal,
            WindowTransparencyLevel.Blur,
            offScreenMargin: new Thickness(0),
            canResize: true);

        Assert.Equal(new CornerRadius(0), blurLevel.CornerRadius);
        Assert.Equal(new Thickness(1), blurLevel.RootBorderThickness);
        Assert.Equal(new Thickness(0), blurLevel.RootPadding);
        Assert.False(blurLevel.ShowRoundedOutlineOverlay);
        Assert.True(blurLevel.ShowLinuxResizeGrips);
    }

    [Fact]
    public void ResolveLayout_LinuxMinimized_DisablesCornersAndResizeGrips()
    {
        WindowChromeLayout minimized = WindowChromeState.ResolveLayout(
            isLinux: true,
            WindowState.Minimized,
            WindowTransparencyLevel.Transparent,
            offScreenMargin: new Thickness(0),
            canResize: true);

        Assert.Equal(new CornerRadius(0), minimized.CornerRadius);
        Assert.False(minimized.ShowRoundedOutlineOverlay);
        Assert.False(minimized.ShowLinuxResizeGrips);
    }

    [Fact]
    public void ResolveLayout_NonLinux_PreservesWindowsDwmLayout()
    {
        var offScreenMargin = new Thickness(6, 7, 8, 9);

        WindowChromeLayout normal = WindowChromeState.ResolveLayout(
            isLinux: false,
            WindowState.Normal,
            WindowTransparencyLevel.Transparent,
            offScreenMargin,
            canResize: true);

        Assert.Equal(new CornerRadius(0), normal.CornerRadius);
        Assert.Equal(new Thickness(1), normal.RootBorderThickness);
        Assert.Equal(new Thickness(0), normal.RootPadding);
        Assert.False(normal.ShowRoundedOutlineOverlay);
        Assert.False(normal.ShowLinuxResizeGrips);

        WindowChromeLayout maximized = WindowChromeState.ResolveLayout(
            isLinux: false,
            WindowState.Maximized,
            WindowTransparencyLevel.Transparent,
            offScreenMargin,
            canResize: true);

        Assert.Equal(new CornerRadius(0), maximized.CornerRadius);
        Assert.Equal(new Thickness(0), maximized.RootBorderThickness);
        Assert.Equal(offScreenMargin, maximized.RootPadding);
        Assert.False(maximized.ShowRoundedOutlineOverlay);
        Assert.False(maximized.ShowLinuxResizeGrips);
    }

    [Theory]
    [InlineData(1536, 816, 1180, 740)] // 1080p @ 125%
    [InlineData(1280, 672, 1180, 648)] // 1080p @ 150%
    [InlineData(2048, 1104, 1180, 740)] // 1440p @ 125%
    [InlineData(1707, 912, 1180, 740)] // 1440p @ 150%
    [InlineData(1097, 570, 1073, 570)] // 1080p @ 175%
    public void ClampInitialSizeToWorkingArea_FitsCommonHiDpiResolutions(
        double workWidth,
        double workHeight,
        double expectedWidth,
        double expectedHeight)
    {
        Size actual = WindowChromeState.ClampInitialSizeToWorkingArea(
            desiredSize: new Size(1180, 740),
            minSize: new Size(960, 600),
            workingAreaLogical: new Size(workWidth, workHeight));

        Assert.Equal(expectedWidth, actual.Width, precision: 2);
        Assert.Equal(expectedHeight, actual.Height, precision: 2);
    }
}
