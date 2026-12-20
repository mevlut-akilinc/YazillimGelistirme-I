using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SinavSistemi.Egitmen.Services.Network;

/// <summary>Öğrencilerin bağlanacağı yerel ağ (LAN/Wi-Fi) IPv4 adresini bulur.</summary>
public static class NetworkInfo
{
    /// <summary>Seçime giren bir adres. Name: adaptörün adı + açıklaması.</summary>
    public record Candidate(string Name, IPAddress Address, bool HasGateway, bool IsPpp = false);

    // Sanal adaptörlerin adresi öğrenci bilgisayarlarından erişilemez, listede gösterilmemeli.
    private static readonly string[] VirtualHints =
        { "virtual", "vmware", "hyper-v", "vethernet", "loopback", "bluetooth", "tap-", "wsl" };

    // VPN adresine yalnızca aynı VPN'e bağlı bilgisayarlar ulaşır. Listeden atılmaz, sona bırakılır:
    // başka ağ yoksa (ör. evden Radmin VPN ile deneme) yine bu adres gösterilir.
    private static readonly string[] VpnHints =
        { "vpn", "radmin", "hamachi", "zerotier", "tailscale", "wireguard", "wintun" };

    /// <summary>Öğrencilerin kullanabileceği adresler, en olası olan ilk sırada.</summary>
    public static IReadOnlyList<string> GetAddresses()
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(n => (Props: n.GetIPProperties(), Nic: n))
            .SelectMany(x => x.Props.UnicastAddresses.Select(a => new Candidate(
                x.Nic.Name + " " + x.Nic.Description,
                a.Address,
                HasGateway: x.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork),
                IsPpp: x.Nic.NetworkInterfaceType == NetworkInterfaceType.Ppp)));

        return Rank(candidates).Select(a => a.ToString()).ToList();
    }

    /// <summary>
    /// Adayları öğrencilere gösterilecek sıraya koyar:
    /// VPN olmayan → varsayılan ağ geçidi olan (hotspot / Wi-Fi / kablo) → özel ağ aralığında olan (192.168.x.x gibi).
    /// </summary>
    public static IReadOnlyList<IPAddress> Rank(IEnumerable<Candidate> candidates) => candidates
        .Where(c => c.Address.AddressFamily == AddressFamily.InterNetwork
                    && !IPAddress.IsLoopback(c.Address)
                    && !c.Address.ToString().StartsWith("169.254.")   // Windows'un DHCP bulamayınca verdiği adres
                    && (IsHotspot(c.Address) || !ContainsAny(c.Name, VirtualHints)))
        .OrderBy(c => c.IsPpp || ContainsAny(c.Name, VpnHints))       // Windows'un kendi VPN'i PPP türünde görünür
        .ThenByDescending(c => c.HasGateway)
        .ThenByDescending(c => IsPrivate(c.Address))
        .Select(c => c.Address)
        .ToList();

    /// <summary>Windows "Mobil etkin nokta" açıkken bu bilgisayarın adresi. Adaptörü "Virtual" adını taşır ama öğrenciler bağlanabilir.</summary>
    private static bool IsHotspot(IPAddress address) => address.ToString() == "192.168.137.1";

    private static bool ContainsAny(string name, string[] hints) =>
        hints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase));

    /// <summary>10.x.x.x, 172.16–31.x.x ve 192.168.x.x: yerel ağlarda kullanılan adresler.</summary>
    private static bool IsPrivate(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }
}
