using CleanSweep.Core.Native;
using Microsoft.Win32;

namespace CleanSweep.Core.Tools;

public sealed class GameDvrStatus
{
    public bool IsEnabled { get; init; }
    public string StatusText => IsEnabled ? "Açık" : "Kapalı";
    public string Details { get; init; } = string.Empty;
}

public static class GameDvrService
{
    private const string HkcuGameDvrPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string HkcuGameConfigStorePath = @"System\GameConfigStore";
    private const string HklmPolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\GameDVR";

    public static GameDvrStatus GetStatus()
    {
        int appCapture = ReadDword(Registry.CurrentUser, HkcuGameDvrPath, "AppCaptureEnabled", defaultValue: 1);
        int gameDvrEnabled = ReadDword(Registry.CurrentUser, HkcuGameConfigStorePath, "GameDVR_Enabled", defaultValue: 1);
        int allowPolicy = ReadDword(Registry.LocalMachine, HklmPolicyPath, "AllowGameDVR", defaultValue: 1);

        bool enabled = !(appCapture == 0 && gameDvrEnabled == 0) && allowPolicy != 0;
        return new GameDvrStatus
        {
            IsEnabled = enabled,
            Details = enabled
                ? "Xbox Game Bar arka plan yakalama etkin."
                : "Xbox Game Bar / GameDVR arka plan yakalama devre dışı."
        };
    }

    public static (bool Success, string Message) SetEnabled(bool enabled)
    {
        int val = enabled ? 1 : 0;
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(HkcuGameDvrPath))
            {
                key.SetValue("AppCaptureEnabled", val, RegistryValueKind.DWord);
            }
            using (var cfgKey = Registry.CurrentUser.CreateSubKey(HkcuGameConfigStorePath))
            {
                cfgKey.SetValue("GameDVR_Enabled", val, RegistryValueKind.DWord);
            }

            bool policyUpdated = false;
            if (NativeFileOps.IsRunningAsAdministrator())
            {
                try
                {
                    using var polKey = Registry.LocalMachine.CreateSubKey(HklmPolicyPath);
                    polKey.SetValue("AllowGameDVR", val, RegistryValueKind.DWord);
                    policyUpdated = true;
                }
                catch { }
            }

            string actionWord = enabled ? "etkinleştirildi" : "devre dışı bırakıldı";
            string suffix = policyUpdated ? " (HKLM sistem ilkesi dahil)" : " (kullanıcı profili)";
            return (true, $"Xbox Game Bar / GameDVR arka plan yakalama {actionWord}{suffix}. Değişikliklerin tam uygulanması için oturumu kapatıp açmanız gerekebilir.");
        }
        catch (Exception ex)
        {
            return (false, $"GameDVR ayarı güncellenemedi: {ex.Message}");
        }
    }

    private static int ReadDword(RegistryKey root, string subKey, string name, int defaultValue)
    {
        try
        {
            using var key = root.OpenSubKey(subKey, writable: false);
            object? val = key?.GetValue(name);
            if (val is int i) return i;
            if (val != null && int.TryParse(val.ToString(), out int parsed)) return parsed;
        }
        catch { }
        return defaultValue;
    }
}
