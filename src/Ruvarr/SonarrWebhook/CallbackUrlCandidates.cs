using System.Net;
using System.Net.Sockets;

using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Ruvarr.SonarrWebhook;

internal interface ICallbackUrlCandidates
{
    IReadOnlyList<Uri> Discover(Uri arrBaseAddress, string callbackPath);
}

// Ruvarr cannot know which of its addresses an *arr host (Sonarr, Radarr) can reach, so it offers
// candidates in order of likelihood and lets the host's notification test pick the first that works.
internal sealed class CallbackUrlCandidates(IServer server, ILogger<CallbackUrlCandidates> logger) : ICallbackUrlCandidates
{
    public IReadOnlyList<Uri> Discover(Uri arrBaseAddress, string callbackPath)
    {
        ArgumentNullException.ThrowIfNull(arrBaseAddress);
        ArgumentException.ThrowIfNullOrWhiteSpace(callbackPath);

        ICollection<string> addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        int? port = ListeningHttpPort(addresses);
        if (port is null)
        {
            logger.LogWarning("Ruvarr is not listening on any plain HTTP address ({Addresses}); no webhook callback URL can be offered to the *arr host", string.Join(", ", addresses));
            return [];
        }

        List<Uri> candidates = [];

        // The local address of a socket routed toward the *arr host is the address it sees Ruvarr from
        // on a shared network, e.g. the container's bridge IP.
        if (LocalAddressToward(arrBaseAddress) is IPAddress localAddress)
        {
            candidates.Add(CallbackUrl(localAddress.ToString(), port.Value, callbackPath));
        }

        candidates.Add(CallbackUrl(Dns.GetHostName(), port.Value, callbackPath));

        return [.. candidates.Distinct()];
    }

    private static int? ListeningHttpPort(IEnumerable<string> addresses) =>
        addresses
            .Select(BindingAddress.Parse)
            .FirstOrDefault(a => a.Scheme == Uri.UriSchemeHttp)?
            .Port;

    private IPAddress? LocalAddressToward(Uri arrBaseAddress)
    {
        try
        {
            // Connecting a UDP socket only selects a route; no packet is sent.
            using Socket socket = new(SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(arrBaseAddress.DnsSafeHost, arrBaseAddress.Port);
            IPAddress address = ((IPEndPoint)socket.LocalEndPoint!).Address;
            return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        }
        catch (SocketException ex)
        {
            logger.LogWarning(ex, "Could not open a socket toward the *arr host {Host} to discover Ruvarr's local address", arrBaseAddress.Host);
            return null;
        }
    }

    private static Uri CallbackUrl(string host, int port, string callbackPath) =>
        new UriBuilder(Uri.UriSchemeHttp, host, port, callbackPath).Uri;
}
