using CleanSweep.Core.Discovery;
using CleanSweep.Core.Models;
using CleanSweep.Core.Uninstall;
using Xunit;

namespace CleanSweep.Tests;

public sealed class MsixUninstallTests
{
    [Fact]
    public void TranslateMsixError_HandlesNonRemovableAndCommonHresultsInTurkish()
    {
        string errCfa = UninstallExecutor.TranslateMsixError(
            "Remove-AppxPackage : Deployment failed with HRESULT: 0x80073CFA, Kaldırma başarısız oldu.",
            "Microsoft.XboxGameCallableUI_1000.25128.1000.0_neutral_neutral_cw5n1h2txyewy");
        Assert.Contains("NonRemovable", errCfa);
        Assert.Contains("0x80073CFA", errCfa);

        string errLocked = UninstallExecutor.TranslateMsixError("error 0x80073D02: app in use", "TestPkg");
        Assert.Contains("0x80073D02", errLocked);
        Assert.Contains("Zorla Kaldır", errLocked);

        string errDep = UninstallExecutor.TranslateMsixError("Deployment error 0x80073CF3 dependency", "TestPkg");
        Assert.Contains("0x80073CF3", errDep);

        string errDenied = UninstallExecutor.TranslateMsixError("HRESULT: 0x80070005 Access is denied", "TestPkg");
        Assert.Contains("0x80070005", errDenied);

        string errGeneric = UninstallExecutor.TranslateMsixError("+ Remove-AppxPackage\n+ ~~~~\nAt line:1 char:1\nÖzel hata satırı", "TestPkg");
        Assert.DoesNotContain("+ Remove-AppxPackage", errGeneric);
        Assert.Contains("Özel hata satırı", errGeneric);
    }

    [Fact]
    public void IsProtectedSystemAppLocation_IdentifiesWindowsSystemApps()
    {
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.True(AppxProvider.IsProtectedSystemAppLocation(Path.Combine(winDir, "SystemApps", "Microsoft.XboxGameCallableUI_cw5n1h2txyewy")));
        Assert.False(AppxProvider.IsProtectedSystemAppLocation(@"C:\Program Files\WindowsApps\Microsoft.WindowsCalculator_11.2607.0.0_x64__8wekyb3d8bbwe"));
        Assert.False(AppxProvider.IsProtectedSystemAppLocation(string.Empty));
    }

    [Fact]
    public async Task SystemComponentMsix_BlockedInBothNativeAndForcedUninstall()
    {
        var protectedApp = new InstalledApp
        {
            Name = "XboxGameCallableUI",
            Source = AppSource.Msix,
            PackageFullName = "Microsoft.XboxGameCallableUI_1000.25128.1000.0_neutral_neutral_cw5n1h2txyewy",
            InstallLocation = @"C:\Windows\SystemApps\Microsoft.XboxGameCallableUI_cw5n1h2txyewy",
            IsSystemComponent = true
        };

        var nativeRes = await UninstallExecutor.RunNativeUninstallerAsync(protectedApp, preferQuiet: false);
        Assert.False(nativeRes.Success);
        Assert.Contains("NonRemovable", nativeRes.Summary);

        var forcedRes = await UninstallExecutor.RunForcedMsixUninstallAsync(protectedApp);
        Assert.False(forcedRes.Success);
        Assert.Contains("NonRemovable", forcedRes.Summary);
    }
}
