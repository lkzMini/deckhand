using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Deckhand.Core.Certificates;

namespace Deckhand.Core.Network;

public sealed record LanEndpoint(string InterfaceName, IPAddress Address, string Url);

/// <summary>
/// Discovers LAN IPv4 addresses. These are only used for display and for the SANs of a
/// newly created certificate; existing certificates are never regenerated when they change.
/// </summary>
public static class NetworkAddresses
{
    public static IReadOnlyList<LanEndpoint> GetLanEndpoints(int port)
    {
        return GetLanInterfaces()
            .Select(item => new LanEndpoint(item.InterfaceName, item.Address, $"https://{item.Address}:{port}"))
            .ToList();
    }

    public static CertificateIdentity GetCertificateIdentity()
    {
        var dnsNames = new List<string>
        {
            Environment.MachineName,
            "localhost",
        };

        var ipAddresses = new List<IPAddress> { IPAddress.Loopback };
        ipAddresses.AddRange(GetLanInterfaces().Select(item => item.Address));

        return new CertificateIdentity(
            dnsNames.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            ipAddresses.Distinct().ToList());
    }

    private static IReadOnlyList<(string InterfaceName, IPAddress Address)> GetLanInterfaces()
    {
        var results = new List<(string InterfaceName, IPAddress Address)>();

        foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (networkInterface.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            if (networkInterface.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            IPInterfaceProperties properties;
            try
            {
                properties = networkInterface.GetIPProperties();
            }
            catch (NetworkInformationException)
            {
                continue;
            }

            foreach (var unicast in properties.UnicastAddresses)
            {
                var address = unicast.Address;
                if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
                {
                    continue;
                }

                var bytes = address.GetAddressBytes();
                if (bytes[0] == 169 && bytes[1] == 254)
                {
                    // Link-local (APIPA) addresses are not useful for phone-to-PC pairing.
                    continue;
                }

                results.Add((networkInterface.Name, address));
            }
        }

        return results
            .DistinctBy(item => item.Address)
            .OrderBy(item => item.InterfaceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Address.ToString(), StringComparer.Ordinal)
            .ToList();
    }
}
