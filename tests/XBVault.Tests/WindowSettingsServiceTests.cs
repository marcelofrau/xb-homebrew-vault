using XBVault.Services;

namespace XBVault.Tests;

public class WindowSettingsServiceTests
{
    [Theory]
    [InlineData(1920, 1040, 1080, 3, 1028)]
    [InlineData(2560, 1400, 1440, 4, 936)]
    [InlineData(2048, 1112, 1440, 4, 936)]
    [InlineData(1707, 933, 1440, 4, 925)]
    public void InitialLayout_FitsPreferredColumnsWithCompactHeight(
        double workWidth, double workHeight, int pixelHeight, int columns, double expectedHeight)
    {
        var (size, maximized) = WindowSettingsService.GetInitialMainWindowLayout(workWidth, workHeight, pixelHeight);
        double catalogWidth = size.Width - 220 - 64;

        Assert.False(maximized);
        Assert.Equal(columns, (int)((catalogWidth + 16) / (240 + 16)));
        Assert.Equal(expectedHeight, size.Height);
        Assert.True(size.Width < workWidth);
        Assert.True(size.Height < workHeight);
    }

    [Theory]
    [InlineData(1024, 1040, 1080)]
    [InlineData(1366, 728, 768)]
    [InlineData(1707, 880, 1440)]
    public void InitialLayout_MaximizesWhenWorkAreaIsSmall(double workWidth, double workHeight, int pixelHeight)
    {
        Assert.True(WindowSettingsService.GetInitialMainWindowLayout(workWidth, workHeight, pixelHeight).Maximized);
    }
}
