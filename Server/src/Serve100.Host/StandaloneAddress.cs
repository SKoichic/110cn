using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Serve100.Host;

internal static class StandaloneAddress
{
    internal static (string Channel, string Game) Resolve()
    {
        var candidates = from nic in NetworkInterface.GetAllNetworkInterfaces()
                         where nic.OperationalStatus == OperationalStatus.Up
                            && nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
                         let properties = nic.GetIPProperties()
                         where properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                             && !g.Address.Equals(IPAddress.Any))
                         from unicast in properties.UnicastAddresses
                         let ip = unicast.Address
                         where ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip)
                            && ip.GetAddressBytes() is not [169, 254, ..] && !ip.Equals(IPAddress.Any)
                         orderby properties.GetIPv4Properties()?.Index, ip.ToString()
                         select ip.ToString();
        // Native auto-selection skips game channels advertised at 127.0.0.1.
        return candidates.FirstOrDefault() is string address ? (address, address) : ("127.0.0.1", "127.0.0.2");
    }
}
