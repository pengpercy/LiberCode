using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace LiberCode.Helpers;

/// <summary>Desktop ingress only. It does not grant authority to any relay or proxy.</summary>
internal static class ScheduledWebhookIngressBoundary
{
    internal static IPAddress BindAddress => IPAddress.Loopback;

    internal static string Authority(int port) => "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);

    internal static bool IsDirectSocket(EndPoint? local, EndPoint? remote, int port) =>
        port is > 0 and <= ushort.MaxValue && local is IPEndPoint endpoint && endpoint.Port == port &&
        endpoint.AddressFamily == AddressFamily.InterNetwork && endpoint.Address.Equals(BindAddress) &&
        remote is IPEndPoint peer && peer.AddressFamily == AddressFamily.InterNetwork && peer.Address.Equals(BindAddress);
}
