using System.Net;
using Microsoft.Extensions.Configuration;

namespace AnalyseDocs.Web;

/// <summary>
/// Entscheidet, welche Clients die WebApp bedienen dürfen. Ohne Konfiguration sind nur
/// Loopback-Verbindungen mit lokalem Host-Header erlaubt; zusätzliche Netze müssen zusammen mit den
/// erwarteten Host-Namen freigeschaltet werden, damit der Schutz vor DNS-Rebinding erhalten bleibt.
/// </summary>
public sealed class AccessPolicy
{
    private static readonly string[] LoopbackHosts = ["127.0.0.1", "localhost", "[::1]"];
    private readonly IPNetwork[] networks;
    private readonly HashSet<string> hosts;

    public AccessPolicy(IConfiguration configuration)
        : this(configuration["Access:AllowedNetworks"], configuration["Access:AllowedHosts"]) { }

    internal AccessPolicy(string? allowedNetworks, string? allowedHosts)
    {
        networks = Split(allowedNetworks).Select(ParseNetwork).ToArray();
        hosts = new HashSet<string>(Split(allowedHosts), StringComparer.OrdinalIgnoreCase);
        if (networks.Length > 0 && hosts.Count == 0)
            throw new InvalidOperationException("Access:AllowedHosts muss gesetzt sein, wenn Access:AllowedNetworks verwendet wird.");
    }

    public IReadOnlyList<string> AllowedNetworks => networks.Select(network => network.ToString()).ToArray();

    public bool IsAllowed(IPAddress? remote, string host)
    {
        if (remote is null || string.IsNullOrEmpty(host)) return false;
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (IPAddress.IsLoopback(remote) && LoopbackHosts.Contains(host, StringComparer.OrdinalIgnoreCase)) return true;
        return hosts.Contains(host) && networks.Any(network => network.Contains(remote));
    }

    private static IEnumerable<string> Split(string? value) =>
        (value ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IPNetwork ParseNetwork(string value)
    {
        if (IPNetwork.TryParse(value, out IPNetwork network)) return network;
        if (IPAddress.TryParse(value, out IPAddress? address))
            return new IPNetwork(address, address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128);
        throw new InvalidOperationException($"Ungültiges Netz in Access:AllowedNetworks: {value}. Erwartet wird z. B. 192.168.1.0/24.");
    }
}
