using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;

namespace ScreenLink.Core.Licensing;

/// <summary>
/// 离线授权。
/// 免费版只能 720p；赞赏后把这台机器的机器码发给作者，
/// 作者用 generate-license.ps1 算一个激活码，填进去解锁 1080p / 2K / 4K。
/// 全程不联网，不需要账号。
/// </summary>
public static class License
{
    private const string Salt = "YDScreenLink-2026-YINGDA";

    public static bool IsPro { get; private set; }

    public static string MachineId => BuildMachineId();

    private static string LicenseFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "YDScreenLink", "license.dat");

    // ------------------------------------------------------------------
    public static void Load()
    {
        try
        {
            if (!File.Exists(LicenseFile)) { IsPro = false; return; }
            var key = File.ReadAllText(LicenseFile).Trim();
            IsPro = Check(key, MachineId);
        }
        catch { IsPro = false; }
    }

    public static bool TryActivate(string key)
    {
        key = Normalize(key);
        if (!Check(key, MachineId)) return false;

        try
        {
            var dir = Path.GetDirectoryName(LicenseFile)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(LicenseFile, key);
        }
        catch { return false; }

        IsPro = true;
        return true;
    }

    public static void Deactivate()
    {
        try { if (File.Exists(LicenseFile)) File.Delete(LicenseFile); } catch { }
        IsPro = false;
    }

    // ------------------------------------------------------------------
    /// <summary>作者发码时用：机器码 → 激活码</summary>
    public static string IssueKey(string machineId)
    {
        var raw = Normalize(machineId) + "|" + Salt;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        var hex = Convert.ToHexString(hash)[..16];
        return $"{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..16]}";
    }

    private static bool Check(string key, string machineId)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        return string.Equals(key, IssueKey(machineId), StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string s) =>
        new string((s ?? "").Where(c => char.IsLetterOrDigit(c)).ToArray()).ToUpperInvariant();

    private static string BuildMachineId()
    {
        var seed = Environment.MachineName;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet
                    or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet))
                    continue;
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                var mac = ni.GetPhysicalAddress()?.ToString();
                if (string.IsNullOrWhiteSpace(mac)) continue;
                seed += "|" + mac;
                break;
            }
        }
        catch { }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("YDMID|" + seed));
        var hex = Convert.ToHexString(hash)[..8];
        return $"{hex[..4]}-{hex[4..8]}";
    }
}