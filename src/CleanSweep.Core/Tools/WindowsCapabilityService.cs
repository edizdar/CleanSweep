using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CleanSweep.Core.Models;
using CleanSweep.Core.Native;

namespace CleanSweep.Core.Tools;

public sealed class WindowsCapabilityItem
{
    public string Name { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string State { get; init; } = "Installed";
}

public sealed class WindowsCapabilityService
{
    private sealed class CapabilityDto
    {
        public string? Name { get; set; }
        public object? State { get; set; }
    }

    public static bool IsSafeRemovableCapability(string? capabilityName)
    {
        if (string.IsNullOrWhiteSpace(capabilityName)) return false;

        string n = capabilityName.Trim();
        if (n.Contains(".Wifi.Client.", StringComparison.OrdinalIgnoreCase) ||
            n.Contains(".Ethernet.Client.", StringComparison.OrdinalIgnoreCase) ||
            n.StartsWith("Language.", StringComparison.OrdinalIgnoreCase) ||
            n.StartsWith("Windows.Kernel.", StringComparison.OrdinalIgnoreCase) ||
            n.StartsWith("OneCoreUAP.", StringComparison.OrdinalIgnoreCase) ||
            n.StartsWith("Tools.Graphics.DirectX", StringComparison.OrdinalIgnoreCase) ||
            n.StartsWith("Microsoft.Windows.Sense.Client", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("Driver", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("WMI", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("NetFx", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public static (string DisplayName, string Description) GetFriendlyInfo(string capabilityName)
    {
        string prefix = capabilityName.Split(["~~~~"], StringSplitOptions.None)[0].Trim();
        return prefix switch
        {
            "App.StepsRecorder" => ("Adım Kaydedici (Steps Recorder)", "Eski sorun bildirme adım kaydedici aracı."),
            "Browser.InternetExplorer" => ("Internet Explorer 11 Modu", "Eski Internet Explorer tarayıcı bileşeni."),
            "Hello.Face.20134" or "Hello.Face" => ("Windows Hello Yüz Tanıma", "Kızılötesi kamera yüz tanıma bileşeni."),
            "MathRecognizer" => ("Matematik Giriş Denetimi", "El yazısı matematik tanıma bileşeni."),
            "Media.WindowsMediaPlayer" => ("Eski Windows Media Player", "Klasik Windows Media Player 12 uygulaması."),
            "Microsoft.Wallpapers.Extended" => ("Genişletilmiş Duvar Kağıtları", "Ekstra yüksek çözünürlüklü sistem duvar kağıtları."),
            "Microsoft.Windows.Notepad.System" => ("Klasik Sistem Not Defteri", "Eski Win32 sistem Not Defteri paketi."),
            "Microsoft.Windows.PowerShell.ISE" => ("Windows PowerShell ISE", "Klasik grafik PowerShell betik düzenleyicisi."),
            "OpenSSH.Client" => ("OpenSSH İstemcisi", "Komut satırı SSH bağlantı aracı."),
            "Print.Fax.Scan" => ("Windows Faks ve Tarama", "Klasik faks ve belge tarama aracı."),
            "Print.Management.Console" => ("Yazdırma Yönetimi Konsolu", "Ağ yazıcıları ve yazdırma sunucusu yönetim konsolu."),
            "VBSCRIPT" => ("VBScript Betik Motoru", "Eski Internet Explorer / WSH Visual Basic Script desteği."),
            _ when prefix.StartsWith("Hello.Face", StringComparison.OrdinalIgnoreCase) => ("Windows Hello Yüz Tanıma", "Kamera tabanlı yüz tanıma bileşeni."),
            _ => (prefix, "İsteğe bağlı Windows sistem bileşeni (DISM Capability).")
        };
    }

    public async Task<List<WindowsCapabilityItem>> GetInstalledCapabilitiesAsync(CancellationToken ct = default)
    {
        var list = new List<WindowsCapabilityItem>();
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; Get-WindowsCapability -Online | Where-Object { $_.State -eq 'Installed' } | Select-Object Name,@{Name='State';Expression={$_.State.ToString()}} | ConvertTo-Json -Compress\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return list;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(25));

            string json = await proc.StandardOutput.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);

            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(json))
                return list;

            json = json.Trim();
            if (json.StartsWith('{')) json = $"[{json}]";

            var items = JsonSerializer.Deserialize<List<CapabilityDto>>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            if (items == null) return list;

            foreach (var dto in items)
            {
                if (string.IsNullOrWhiteSpace(dto.Name) || !IsSafeRemovableCapability(dto.Name))
                    continue;

                var (display, desc) = GetFriendlyInfo(dto.Name);
                list.Add(new WindowsCapabilityItem
                {
                    Name = dto.Name,
                    DisplayName = display,
                    Description = desc,
                    State = dto.State?.ToString() ?? "Installed"
                });
            }

            list.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
        }

        return list;
    }

    public async Task<OperationResult> RemoveCapabilityAsync(string capabilityName, CancellationToken ct = default)
    {
        var result = new OperationResult();
        if (!NativeFileOps.IsRunningAsAdministrator())
        {
            result.Success = false;
            result.Summary = "Windows bileşenlerini kaldırmak için CleanSweep'i Yönetici olarak başlatın.";
            result.Errors.Add(result.Summary);
            return result;
        }

        if (!IsSafeRemovableCapability(capabilityName))
        {
            result.Success = false;
            result.Summary = $"Güvenlik kalkanı: '{capabilityName}' kritik ağ/dil/çekirdek bileşeni olduğu için kaldırılması engellendi.";
            result.Errors.Add(result.Summary);
            return result;
        }

        try
        {
            string safeName = capabilityName.Replace("'", "''");
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; $OutputEncoding = [System.Text.Encoding]::UTF8; Remove-WindowsCapability -Online -Name '{safeName}' -ErrorAction Stop | Out-Null\"",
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
                result.Summary = "PowerShell Remove-WindowsCapability başlatılamadı.";
                result.Errors.Add(result.Summary);
                return result;
            }

            string err = await proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            result.Success = proc.ExitCode == 0;
            if (result.Success)
            {
                var (friendly, _) = GetFriendlyInfo(capabilityName);
                result.Summary = $"'{friendly}' bileşeni DISM üzerinden kaldırıldı. Değişikliğin tamamen yansıması için bilgisayarı yeniden başlatmanız önerilir.";
            }
            else
            {
                string cleaned = string.Join(" ", err.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .Where(l => !l.TrimStart().StartsWith('+') && !l.TrimStart().StartsWith('~') && !l.StartsWith("At line:", StringComparison.OrdinalIgnoreCase)));
                result.Summary = string.IsNullOrWhiteSpace(cleaned)
                    ? $"Bileşen kaldırılamadı (çıkış kodu: {proc.ExitCode})."
                    : $"Bileşen kaldırılamadı: {cleaned}";
                result.Errors.Add(result.Summary);
            }
            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Summary = $"Bileşen kaldırma hatası: {ex.Message}";
            result.Errors.Add(ex.Message);
            return result;
        }
    }
}
