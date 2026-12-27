using System.Net;

namespace Cove.Api.Auth;

public static class Addresses
{
    /// <summary>One IPv4 address, or an IPv6 network of 64 bits: a single machine can use every address in one of those.</summary>
    public static string Neighborhood(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? Convert.ToHexStringLower(address.GetAddressBytes()[..8]) : address.ToString();
    }
}
