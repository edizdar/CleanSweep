using System.Diagnostics;
using System.Text;
using CleanSweep.Core.Discovery;
using CleanSweep.Core.Models;
using CleanSweep.Core.Safety;

namespace CleanSweep.Core.Uninstall;

public static class UninstallExecutor
{
    public static async Task<OperationResult> RunNativeUninstallerAsync(
        InstalledApp app,
        bool preferQuiet,
        CancellationToken cancellationToken = default)
    {
        var result = new OperationResult();

        if (app.Source == AppSource.Msix && !string.IsNullOrWhiteSpace(app.PackageFullName))
        {
            if (app.IsSystemComponent || AppxProvider.IsProtectedSystemAppLocation(app.InstallLocation))
            {
                result.Success = false;
                result.Summary = $"'{app.Name}' Windows'un korumalı çekirdek sistem bileşeni (NonRemovable) olduğu için Windows tarafından kaldırılmasına izin verilmiyor.";
                result.Errors.Add(result.Summary);
                return result;
            }
            return await RunMsixUninstallAsync(app.PackageFullName, cancellationToken);
        }

        string cmd = preferQuiet
            ? (!string.IsNullOrWhiteSpace(app.QuietUninstallString) ? app.QuietUninstallString :
               !string.IsNullOrWhiteSpace(app.SuggestedQuietCommand) ? app.SuggestedQuietCommand : app.UninstallString)
            : app.UninstallString;

        if (string.IsNullOrWhiteSpace(cmd))
        {
            result.Success = false;
            result.Summary = "Bu uygulama için kayıtlı bir kaldırma komutu bulunamadı.";
            result.Errors.Add(result.Summary);
            return result;
        }

        try
        {
            var (exe, args) = SplitCommand(cmd);
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = !preferQuiet,
                CreateNoWindow = preferQuiet
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                result.Success = false;
                result.Summary = $"Kaldırma süreci başlatılamadı: {cmd}";
                result.Errors.Add(result.Summary);
                return result;
            }

            await proc.WaitForExitAsync(cancellationToken);
            result.Success = proc.ExitCode == 0 || proc.ExitCode == 3010; // 3010 = reboot required
            result.Summary = result.Success
                ? $"Yerleşik kaldırıcı tamamlandı (Çıkış kodu: {proc.ExitCode})."
                : $"Yerleşik kaldırıcı hata kodu ile sonlandı: {proc.ExitCode}.";
            if (!result.Success) result.Errors.Add(result.Summary);
            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Summary = $"Kaldırma komutu çalıştırılamadı: {ex.Message}";
            result.Errors.Add(ex.Message);
            return result;
        }
    }

    private static async Task<OperationResult> RunMsixUninstallAsync(string packageFullName, CancellationToken ct)
    {
        var result = new OperationResult();
        try
        {
            string safePkg = packageFullName.Replace("'", "''");
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; $OutputEncoding = [System.Text.Encoding]::UTF8; Remove-AppxPackage -Package '{safePkg}' -ErrorAction Stop\"",
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                result.Success = false;
                result.Summary = "PowerShell Remove-AppxPackage başlatılamadı.";
                result.Errors.Add(result.Summary);
                return result;
            }

            string err = await proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            result.Success = proc.ExitCode == 0;
            if (result.Success)
            {
                result.Summary = "Microsoft Store (MSIX) paketi başarıyla kaldırıldı.";
            }
            else
            {
                string cleanErr = TranslateMsixError(err, packageFullName);
                result.Summary = cleanErr;
                result.Errors.Add(cleanErr);
            }
            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Summary = $"MSIX kaldırma hatası: {ex.Message}";
            result.Errors.Add(ex.Message);
            return result;
        }
    }

    public static async Task<OperationResult> RunForcedMsixUninstallAsync(InstalledApp app, CancellationToken ct = default)
    {
        var result = new OperationResult();
        if (app.IsSystemComponent || AppxProvider.IsProtectedSystemAppLocation(app.InstallLocation))
        {
            result.Success = false;
            result.Summary = $"'{app.Name}' Windows çekirdek sistem bileşeni (NonRemovable) olduğu için Zorla Kaldırma ile de silinemez.";
            result.Errors.Add(result.Summary);
            return result;
        }

        if (string.IsNullOrWhiteSpace(app.PackageFullName))
        {
            result.Success = false;
            result.Summary = "Geçerli MSIX paket kimliği bulunamadı.";
            result.Errors.Add(result.Summary);
            return result;
        }

        TerminateProcessesInLocation(app.InstallLocation);

        try
        {
            string safePkg = app.PackageFullName.Replace("'", "''");
            string shortName = app.PackageFullName.Split('_')[0].Replace("'", "''");
            string script =
                "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; $OutputEncoding = [System.Text.Encoding]::UTF8; " +
                $"$pkg = '{safePkg}'; $short = '{shortName}'; " +
                "try { Remove-AppxPackage -Package $pkg -AllUsers -ErrorAction SilentlyContinue } catch {}; " +
                "try { Remove-AppxPackage -Package $pkg -ErrorAction SilentlyContinue } catch {}; " +
                "try { Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object { $_.PackageName -eq $pkg -or ($_.DisplayName -and $_.DisplayName -eq $short) } | Remove-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Out-Null } catch {}; " +
                "$still = Get-AppxPackage -AllUsers -ErrorAction SilentlyContinue | Where-Object { $_.PackageFullName -eq $pkg }; " +
                "if (-not $still) { $still = Get-AppxPackage -ErrorAction SilentlyContinue | Where-Object { $_.PackageFullName -eq $pkg } }; " +
                "if ($still) { [Console]::Error.WriteLine('Paket -AllUsers ve Provisioned temizliğinden sonra hâlâ sistemde mevcut.'); exit 1 } else { exit 0 }";

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script}\"",
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                result.Success = false;
                result.Summary = "Zorla MSIX kaldırma başlatılamadı.";
                result.Errors.Add(result.Summary);
                return result;
            }

            string err = await proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            result.Success = proc.ExitCode == 0;
            if (result.Success)
            {
                result.Summary = "MSIX paketi zorla kaldırıldı (-AllUsers + Provisioned temizliği).";
            }
            else
            {
                string cleanErr = TranslateMsixError(err, app.PackageFullName);
                result.Summary = cleanErr;
                result.Errors.Add(cleanErr);
            }
            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Summary = $"Zorla MSIX kaldırma hatası: {ex.Message}";
            result.Errors.Add(ex.Message);
            return result;
        }
    }

    public static string TranslateMsixError(string? rawError, string packageFullName)
    {
        string err = (rawError ?? string.Empty).Trim();
        if (err.Contains("0x80073CFA", StringComparison.OrdinalIgnoreCase) ||
            err.Contains("0x80070032", StringComparison.OrdinalIgnoreCase) ||
            err.Contains("part of Windows and cannot be uninstalled", StringComparison.OrdinalIgnoreCase))
        {
            return $"Windows bu paketi korumalı çekirdek sistem bileşeni (NonRemovable / 0x80073CFA) olarak işaretlemiş: {packageFullName}. Windows kararlılığını bozabileceği için sistem tarafından silinmesi engelleniyor.";
        }

        if (err.Contains("0x80073D02", StringComparison.OrdinalIgnoreCase))
            return "Uygulama şu anda çalışıyor veya arka planda kullanımda (0x80073D02). Kapatıp 'Zorla Kaldır' ile tekrar deneyin.";

        if (err.Contains("0x80073CF3", StringComparison.OrdinalIgnoreCase))
            return "Başka bir yüklü paket bu uygulamaya bağımlı olduğu için kaldırılamadı (0x80073CF3).";

        if (err.Contains("0x80070005", StringComparison.OrdinalIgnoreCase) ||
            err.Contains("Access is denied", StringComparison.OrdinalIgnoreCase))
        {
            return "Erişim engellendi (0x80070005). Sağ üstten CleanSweep'i 'Yönetici Olarak Başlat' ile açıp tekrar deneyin.";
        }

        if (string.IsNullOrWhiteSpace(err))
            return $"MSIX paketi kaldırılamadı: {packageFullName}.";

        foreach (string line in err.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("+") || trimmed.StartsWith("~") || trimmed.StartsWith("At line:", StringComparison.OrdinalIgnoreCase))
                continue;
            return $"MSIX paketi kaldırılamadı: {trimmed}";
        }

        return $"MSIX paketi kaldırılamadı: {packageFullName}.";
    }

    private static void TerminateProcessesInLocation(string? installLocation)
    {
        if (string.IsNullOrWhiteSpace(installLocation)) return;
        string normLoc = SafetyGuard.NormalizeFilePath(installLocation);
        if (string.IsNullOrWhiteSpace(normLoc)) return;

        try
        {
            foreach (var proc in Process.GetProcesses())
            {
                if (proc.Id == Environment.ProcessId || SafetyGuard.IsProtectedProcessName(proc.ProcessName))
                    continue;
                try
                {
                    string? exe = proc.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(exe) &&
                        SafetyGuard.NormalizeFilePath(exe).StartsWith(normLoc + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(3000);
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    public static bool IsWingetAvailable()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "winget.exe",
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            return proc.WaitForExit(3000) && proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<OperationResult> TryWingetUninstallAsync(InstalledApp app, CancellationToken ct = default)
    {
        var result = new OperationResult();
        if (app.IsSystemComponent || AppxProvider.IsProtectedSystemAppLocation(app.InstallLocation))
        {
            result.Success = false;
            result.Summary = $"'{app.Name}' korumalı sistem bileşeni olduğu için winget ile de kaldırılamaz.";
            result.Errors.Add(result.Summary);
            return result;
        }

        string safeName = (app.Name ?? string.Empty).Replace("\"", "").Trim();
        if (string.IsNullOrWhiteSpace(safeName))
        {
            result.Success = false;
            result.Summary = "Geçerli uygulama adı bulunamadı.";
            result.Errors.Add(result.Summary);
            return result;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "winget.exe",
                Arguments = $"uninstall --name \"{safeName}\" --exact --silent --accept-source-agreements --disable-interactivity",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                result.Success = false;
                result.Summary = "winget.exe başlatılamadı.";
                result.Errors.Add(result.Summary);
                return result;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(90));

            string stdout = await proc.StandardOutput.ReadToEndAsync(cts.Token);
            string stderr = await proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);

            result.Success = proc.ExitCode == 0;
            if (result.Success)
            {
                result.Summary = $"'{app.Name}' resmi winget paket yöneticisi ile kaldırıldı.";
            }
            else
            {
                string detail = !string.IsNullOrWhiteSpace(stderr) ? stderr.Trim() : stdout.Trim();
                result.Summary = string.IsNullOrWhiteSpace(detail)
                    ? $"winget kaldırma başarısız oldu (çıkış kodu: {proc.ExitCode})."
                    : $"winget kaldırma tamamlanamadı (çıkış kodu: {proc.ExitCode}).";
                if (!string.IsNullOrWhiteSpace(detail))
                    result.Errors.Add(detail);
            }
            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Summary = $"winget çalıştırılamadı: {ex.Message}";
            result.Errors.Add(ex.Message);
            return result;
        }
    }

    public static async Task<bool> TryCreateSystemRestorePointAsync(string description)
    {
        try
        {
            string safeDesc = description.Replace("'", "");
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -Command \"Checkpoint-Computer -Description '{safeDesc}' -RestorePointType 'APPLICATION_UNINSTALL'\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            await proc.WaitForExitAsync();
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static (string Executable, string Arguments) SplitCommand(string command)
    {
        string trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1)
            {
                string exe = trimmed[1..endQuote];
                string args = trimmed[(endQuote + 1)..].Trim();
                return (exe, args);
            }
        }

        int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0)
        {
            string exe = trimmed[..(exeIdx + 4)];
            string args = trimmed[(exeIdx + 4)..].Trim();
            return (exe, args);
        }

        int firstSpace = trimmed.IndexOf(' ');
        if (firstSpace > 0)
        {
            return (trimmed[..firstSpace], trimmed[(firstSpace + 1)..].Trim());
        }

        return (trimmed, string.Empty);
    }
}
