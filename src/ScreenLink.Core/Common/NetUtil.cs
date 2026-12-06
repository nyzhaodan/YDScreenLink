using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ScreenLink.Core.Common;

/// <summary>
/// 网络工具。方案 §4.2 要求遍历所有网卡发送定向广播，
/// 否则双网卡（有线 + 无线）机器会漏设备。
/// </summary>
public static class NetUtil
{
    public sealed record InterfaceInfo(string Name, IPAddress Address, IPAddress Mask, IPAddress Broadcast, bool IsWireless);

    public static IReadOnlyList<InterfaceInfo> GetIPv4Interfaces()
    {
        var list = new List<InterfaceInfo>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            bool wireless = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (IPAddress.IsLoopback(ua.Address)) continue;
                var mask = ua.IPv4Mask;
                if (mask is null) continue;

                var broadcast = ComputeBroadcast(ua.Address, mask);
                list.Add(new InterfaceInfo(ni.Name, ua.Address, mask, broadcast, wireless));
            }
        }
        return list;
    }

    public static IReadOnlyList<IPAddress> GetLocalIPv4() =>
        GetIPv4Interfaces().Select(i => i.Address).ToList();

    public static IReadOnlyList<IPAddress> GetBroadcastAddresses()
    {
        var result = new List<IPAddress> { IPAddress.Broadcast };
        foreach (var info in GetIPv4Interfaces())
            if (!result.Contains(info.Broadcast)) result.Add(info.Broadcast);
        return result;
    }

    /// <summary>
    /// 找真正对外的那个网卡：优先有默认网关、非虚拟、非无线的。
    /// 机器上装了 Hyper-V / VMware / 各种虚拟网卡时，光取第一个会拿到 192.168.x.x 的虚拟地址。
    /// </summary>
    public static IPAddress? GetPrimaryIPv4()
    {
        IPAddress? best = null;
        int bestScore = -1;

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            var props = ni.GetIPProperties();
            bool hasGateway = props.GatewayAddresses.Any(g =>
                g.Address is not null && !g.Address.Equals(IPAddress.Any));

            string label = (ni.Name + " " + ni.Description).ToLowerInvariant();
            bool virtualNic =
                label.Contains("virtual") || label.Contains("hyper-v") || label.Contains("vmware") ||
                label.Contains("virtualbox") || label.Contains("tap") || label.Contains("docker") ||
                label.Contains("loopback") || label.Contains("vEthernet".ToLowerInvariant()) ||
                label.Contains("wsl") || label.Contains("tailscale") || label.Contains("zerotier");

            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (IPAddress.IsLoopback(ua.Address)) continue;

                int score = 0;
                if (hasGateway) score += 8;
                if (!virtualNic) score += 4;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet) score += 2;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = ua.Address;
                }
            }
        }
        return best;
    }

    /// <summary>
    /// 扫描网段时只认真正对外的网卡。
    /// 机器上一堆 Hyper-V / VMware 虚拟网卡，全扫一遍会有好几千个地址，
    /// 一轮扫不完下一轮又开始，设备表就一直是空的。
    /// </summary>
    public static IReadOnlyList<InterfaceInfo> GetScanInterfaces()
    {
        var result = new List<InterfaceInfo>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            string label = (ni.Name + " " + ni.Description).ToLowerInvariant();
            bool virtualNic =
                label.Contains("virtual") || label.Contains("hyper-v") || label.Contains("vmware") ||
                label.Contains("virtualbox") || label.Contains("tap") || label.Contains("docker") ||
                label.Contains("vethernet") || label.Contains("wsl") ||
                label.Contains("tailscale") || label.Contains("zerotier") || label.Contains("bluetooth");
            if (virtualNic) continue;

            var props = ni.GetIPProperties();
            bool hasGateway = props.GatewayAddresses.Any(g =>
                g.Address is not null && !g.Address.Equals(IPAddress.Any));

            bool wireless = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (IPAddress.IsLoopback(ua.Address)) continue;
                var mask = ua.IPv4Mask;
                if (mask is null) continue;
                if (!hasGateway) continue;      // 没网关的网段扫了也没用

                result.Add(new InterfaceInfo(ni.Name, ua.Address, mask,
                    ComputeBroadcast(ua.Address, mask), wireless));
            }
        }
        return result;
    }

    public static IPAddress ComputeBroadcast(IPAddress address, IPAddress mask)
    {
        var a = address.GetAddressBytes();
        var m = mask.GetAddressBytes();
        var b = new byte[4];
        for (int i = 0; i < 4; i++) b[i] = (byte)(a[i] | ~m[i]);
        return new IPAddress(b);
    }

    /// <summary>计算网段内可扫描的主机地址（排除网络号与广播地址）。</summary>
    public static IEnumerable<IPAddress> EnumerateSubnet(IPAddress address, IPAddress mask, int maxHosts = 1024)
    {
        var a = address.GetAddressBytes();
        var m = mask.GetAddressBytes();
        uint ip = ToUInt(a), mk = ToUInt(m);
        uint network = ip & mk;
        uint broadcast = network | ~mk;
        uint count = broadcast - network - 1;
        if (count > maxHosts) count = (uint)maxHosts;
        for (uint i = 1; i <= count; i++)
            yield return FromUInt(network + i);
    }

    private static uint ToUInt(byte[] b) => ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];

    private static IPAddress FromUInt(uint v) =>
        new(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
}