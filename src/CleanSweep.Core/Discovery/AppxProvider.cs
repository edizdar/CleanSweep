using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using CleanSweep.Core.Models;

namespace CleanSweep.Core.Discovery;

public sealed class AppxProvider : IAppDiscoveryProvider
{
    public AppSource Source => AppSource.Msix;

    private sealed class AppxDto
    {
        public string? Name { get; set; }
        public string? PackageFullName { get; set; }
        public string? PackageFamilyName { get; set; }
        public string? Publisher { get; set; }
        public string? Version { get; set; }
        public string? InstallLocation { get; set; }
        public bool NonRemovable { get; set; }
    }

    public static bool IsProtectedSystemAppLocation(string? installLocation)
    {
        if (string.IsNullOrWhiteSpace(installLocation)) return false;
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
        string systemApps = Path.Combine(winDir, "SystemApps") + "\\";
        return installLocation.StartsWith(systemApps, StringComparison.OrdinalIgnoreCase)
            || installLocation.Equals(Path.Combine(winDir, "SystemApps"), StringComparison.OrdinalIgnoreCase)
            || installLocation.Contains(@"\Windows\SystemApps\", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyList<InstalledApp>> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<InstalledApp>();
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.IsResourcePackage } | Select-Object Name,PackageFullName,PackageFamilyName,Publisher,Version,InstallLocation,NonRemovable | ConvertTo-Json -Compress\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return list;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(15));

            string json = await proc.StandardOutput.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);

            if (string.IsNullOrWhiteSpace(json)) return list;
            json = json.Trim();
            if (json.StartsWith('{')) json = $"[{json}]";

            var items = JsonSerializer.Deserialize<List<AppxDto>>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (items == null) return list;

            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.PackageFullName))
                    continue;

                string publisher = ExtractCn(item.Publisher ?? string.Empty);
                if (Guid.TryParse(publisher, out _))
                    publisher = "Microsoft Store";
                else if (publisher.Contains("Microsoft Windows", StringComparison.OrdinalIgnoreCase))
                    publisher = "Microsoft Windows";

                string displayName = TryReadManifestDisplayName(item.InstallLocation) ?? CleanPackageName(item.Name);

                list.Add(new InstalledApp
                {
                    Id = $"msix:{item.PackageFullName}",
                    Name = displayName,
                    Publisher = publisher,
                    Version = item.Version ?? string.Empty,
                    Source = AppSource.Msix,
                    InstallerType = InstallerType.Msix,
                    InstallLocation = item.InstallLocation ?? string.Empty,
                    PackageFullName = item.PackageFullName,
                    PackageFamilyName = item.PackageFamilyName ?? string.Empty,
                    IsSystemComponent = item.NonRemovable || IsProtectedSystemAppLocation(item.InstallLocation),
                    UninstallString = $"powershell.exe -NoProfile -Command \"Remove-AppxPackage -Package '{item.PackageFullName}'\"",
                    QuietUninstallString = $"powershell.exe -NoProfile -Command \"Remove-AppxPackage -Package '{item.PackageFullName}'\"",
                    SuggestedQuietCommand = $"powershell.exe -NoProfile -Command \"Remove-AppxPackage -Package '{item.PackageFullName}'\""
                });
            }
        }
        catch
        {
            // Gracefully return empty if PowerShell/Appx query fails or times out
        }

        return list;
    }

    private static string? TryReadManifestDisplayName(string? installLocation)
    {
        if (string.IsNullOrWhiteSpace(installLocation)) return null;
        try
        {
            string manifestPath = Path.Combine(installLocation, "AppxManifest.xml");
            if (!File.Exists(manifestPath)) return null;

            var doc = XDocument.Load(manifestPath);
            string? val = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value;
            if (!string.IsNullOrWhiteSpace(val) &&
                !val.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
            {
                return val.Trim();
            }
        }
        catch { }
        return null;
    }

    private static string CleanPackageName(string rawName)
    {
        if (rawName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase))
            return rawName["Microsoft.".Length..];
        if (rawName.StartsWith("MicrosoftWindows.", StringComparison.OrdinalIgnoreCase))
            return rawName["MicrosoftWindows.".Length..];
        return rawName;
    }

    private static string ExtractCn(string distinguishedName)
    {
        if (string.IsNullOrWhiteSpace(distinguishedName)) return string.Empty;
        foreach (string part in distinguishedName.Split(','))
        {
            string trimmed = part.Trim();
            if (trimmed.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
                return trimmed[3..].Trim('"');
        }
        return distinguishedName;
    }
}
