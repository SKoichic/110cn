using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Serve100.Host;

/// <summary>
/// 单机端（登录器 + Host 共用）的本机对外地址选择。
/// 只有客户端真正连得到的物理网卡地址可用：虚拟机、容器、VPN 和 Hyper-V 虚拟交换机
/// 往往也带默认网关且序号更靠前，但客户端连上去只会表现为“频道能进、切换连不上”。
/// </summary>
internal static class StandaloneAddress
{
    /// <summary>虚拟/隧道网卡描述或名称特征。命中这些词的网卡不参与首选。</summary>
    private static readonly string[] VirtualAdapterMarkers =
    [
        "vmware", "virtualbox", "vbox", "hyper-v", "vethernet", "virtual ethernet",
        "tap-", "tap adapter", "tun", "wsl", "docker", "loopback", "pseudo",
        "vpn", "openvpn", "wireguard", "zerotier", "tailscale", "hamachi", "radmin", "虚拟"
    ];

    /// <summary>
    /// 选择本机对外 IPv4。显式配置的非回环地址优先；否则取第一块"有网关且不是虚拟网卡"的网卡，
    /// 没有物理网卡时再退回全部候选。原生客户端会自动跳过 127.0.0.1，所以最后的兜底用回环。
    /// </summary>
    internal static (string Channel, string Game) Resolve(string? configured = null)
    {
        if (IsLocalUnicast(configured)) return (configured!, configured!);
        string? address = Candidates(includeVirtual: false).FirstOrDefault()
            ?? Candidates(includeVirtual: true).FirstOrDefault();
        return address is not null ? (address, address) : ("127.0.0.1", "127.0.0.2");
    }

    /// <summary>该地址是否为本机已启用的非回环、非链路本地 IPv4。</summary>
    internal static bool IsLocalUnicast(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !IPAddress.TryParse(value, out IPAddress? ip)
            || ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any))
            return false;
        if (ip.GetAddressBytes() is [169, 254, ..]) return false;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.GetIPProperties().UnicastAddresses.Any(u => ip.Equals(u.Address))) return true;
        }
        return false;
    }

    private static IEnumerable<string> Candidates(bool includeVirtual)
    {
        var candidates = from nic in NetworkInterface.GetAllNetworkInterfaces()
                         where nic.OperationalStatus == OperationalStatus.Up
                            && nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
                         where includeVirtual || !IsVirtual(nic)
                         let properties = nic.GetIPProperties()
                         where properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                             && !g.Address.Equals(IPAddress.Any))
                         from unicast in properties.UnicastAddresses
                         let ip = unicast.Address
                         where ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip)
                            && ip.GetAddressBytes() is not [169, 254, ..] && !ip.Equals(IPAddress.Any)
                         orderby properties.GetIPv4Properties()?.Index, ip.ToString()
                         select ip.ToString();
        return candidates.ToArray();
    }

    private static bool IsVirtual(NetworkInterface nic)
    {
        string text = (nic.Description + " " + nic.Name).ToLowerInvariant();
        return VirtualAdapterMarkers.Any(marker => text.Contains(marker, StringComparison.Ordinal));
    }
}
