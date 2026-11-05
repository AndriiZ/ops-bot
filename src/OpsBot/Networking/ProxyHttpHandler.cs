using System.Net;
using Microsoft.Extensions.Logging;

namespace OpsBot.Networking;

/// <summary>
/// Makes the HTTP handler for the requests through the proxies of <c>Reachability:Proxy</c> and <c>Reachability:Proxies</c>:
/// the requests go through the main proxy, and through the next one if it does not work (<see cref="ProxyFailoverHandler"/>).
/// </summary>
public static partial class ProxyHttpHandler
{
    /// <summary>A proxy that does not accept the connection in this period does not work: the next proxy goes.</summary>
    public static readonly TimeSpan ProxyConnectTimeout = TimeSpan.FromSeconds(30);

    private static readonly string[] ProxySchemes = ["socks5", "socks4", "socks4a", "http", "https"];

    [LoggerMessage(Level = LogLevel.Warning, Message = "The proxy {Proxy} did not work, the next proxy goes: {Reason}")]
    public static partial void LogProxyFailed(ILogger logger, string proxy, string reason);

    /// <summary>Without proxies: a direct connection. Else the failover between the proxies in the order of priority.</summary>
    /// <param name="proxies">The proxies in the order of priority.</param>
    /// <param name="settingName">The name of the setting for the error message.</param>
    /// <param name="time">The clock of the wait period of a failed proxy.</param>
    /// <param name="onFailure">Receives the proxy and the reason after each failure.</param>
    public static HttpMessageHandler Create(
        IReadOnlyList<ProxyEndpoint> proxies, string settingName, TimeProvider? time = null, Action<ProxyEndpoint, string>? onFailure = null)
    {
        ArgumentNullException.ThrowIfNull(proxies);
        if (proxies.Count == 0)
        {
            return new SocketsHttpHandler();
        }

        return new ProxyFailoverHandler(
            [.. proxies.Select(p => (p, (HttpMessageHandler)ForProxy(p, settingName)))],
            time,
            onFailure: onFailure);
    }

    /// <summary>The handler for one proxy.</summary>
    /// <param name="proxy">The proxy.</param>
    /// <param name="settingName">The name of the setting for the error message.</param>
    public static SocketsHttpHandler ForProxy(ProxyEndpoint proxy, string settingName)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        if (!Uri.TryCreate(proxy.Url, UriKind.Absolute, out var uri) || !ProxySchemes.Contains(uri.Scheme))
        {
            throw new InvalidOperationException(
                $"{settingName}: a proxy must be an address like socks5://host:port or http://host:port, not '{proxy.Url}'.");
        }

        var webProxy = new WebProxy(uri);
        if (!string.IsNullOrEmpty(proxy.Username))
        {
            webProxy.Credentials = new NetworkCredential(proxy.Username, proxy.Password);
        }

        return new SocketsHttpHandler { Proxy = webProxy, UseProxy = true, ConnectTimeout = ProxyConnectTimeout };
    }
}
