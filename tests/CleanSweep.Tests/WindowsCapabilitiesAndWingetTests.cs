using CleanSweep.Core.Models;
using CleanSweep.Core.Tools;
using CleanSweep.Core.Uninstall;
using Xunit;

namespace CleanSweep.Tests;

public sealed class WindowsCapabilitiesAndWingetTests
{
    [Fact]
    public void IsSafeRemovableCapability_AllowsOptionalFeaturesAndBlocksDriversLanguagesKernel()
    {
        Assert.True(WindowsCapabilityService.IsSafeRemovableCapability("App.StepsRecorder~~~~0.0.1.0"));
        Assert.True(WindowsCapabilityService.IsSafeRemovableCapability("Browser.InternetExplorer~~~~0.0.11.0"));
        Assert.True(WindowsCapabilityService.IsSafeRemovableCapability("Media.WindowsMediaPlayer~~~~0.0.12.0"));
        Assert.True(WindowsCapabilityService.IsSafeRemovableCapability("Print.Fax.Scan~~~~0.0.1.0"));

        Assert.False(WindowsCapabilityService.IsSafeRemovableCapability("Microsoft.Windows.Wifi.Client.Intel.Netwtw10~~~~0.0.1.0"));
        Assert.False(WindowsCapabilityService.IsSafeRemovableCapability("Microsoft.Windows.Ethernet.Client.Intel.E2f68~~~~0.0.1.0"));
        Assert.False(WindowsCapabilityService.IsSafeRemovableCapability("Language.Basic~~~tr-TR~0.0.1.0"));
        Assert.False(WindowsCapabilityService.IsSafeRemovableCapability("Windows.Kernel.LA57~~~~0.0.1.0"));
        Assert.False(WindowsCapabilityService.IsSafeRemovableCapability("Microsoft.Windows.Sense.Client~~~~"));
        Assert.False(WindowsCapabilityService.IsSafeRemovableCapability("CustomAudioDriver~~~~0.0.1.0"));
        Assert.False(WindowsCapabilityService.IsSafeRemovableCapability(" "));
    }

    [Fact]
    public void GetFriendlyInfo_ReturnsTurkishLabelsForKnownCapabilities()
    {
        var (title, desc) = WindowsCapabilityService.GetFriendlyInfo("Media.WindowsMediaPlayer~~~~0.0.12.0");
        Assert.Contains("Media Player", title);
        Assert.False(string.IsNullOrWhiteSpace(desc));

        var (ieTitle, _) = WindowsCapabilityService.GetFriendlyInfo("Browser.InternetExplorer~~~~0.0.11.0");
        Assert.Contains("Internet Explorer", ieTitle);
    }

    [Fact]
    public void GameDvrService_GetStatus_ReturnsValidStatusObject()
    {
        var status = GameDvrService.GetStatus();
        Assert.False(string.IsNullOrWhiteSpace(status.StatusText));
        Assert.False(string.IsNullOrWhiteSpace(status.Details));
    }

    [Fact]
    public async Task TryWingetUninstallAsync_RefusesProtectedSystemComponent()
    {
        var protectedApp = new InstalledApp
        {
            Name = "XboxGameCallableUI",
            IsSystemComponent = true,
            InstallLocation = @"C:\Windows\SystemApps\Microsoft.XboxGameCallableUI_cw5n1h2txyewy"
        };

        var res = await UninstallExecutor.TryWingetUninstallAsync(protectedApp);
        Assert.False(res.Success);
        Assert.Contains("korumalı", res.Summary, StringComparison.OrdinalIgnoreCase);
    }
}
