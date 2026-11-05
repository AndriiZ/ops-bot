namespace OpsBot.Networking;

/// <summary>One proxy: <c>socks5://host:port</c> (or socks4, http, https) with an optional user name and password.</summary>
public sealed class ProxyEndpoint
{
    public string? Url { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }

    /// <summary>«host:port» without the user name and the password: for the messages and the logs.</summary>
    public string Address => Uri.TryCreate(Url, UriKind.Absolute, out var uri) ? $"{uri.Host}:{uri.Port}" : "?";

    /// <summary>
    /// The proxies in the order of priority: the single proxy setting (<c>Proxy</c>, <c>ProxyUsername</c>, <c>ProxyPassword</c>)
    /// first, then the list <c>Proxies</c>. The method skips the items without an address and the repeated addresses.
    /// </summary>
    public static IReadOnlyList<ProxyEndpoint> Merge(string? proxy, string? username, string? password, IEnumerable<ProxyEndpoint>? proxies)
    {
        var all = new List<ProxyEndpoint>();
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            all.Add(new ProxyEndpoint { Url = proxy.Trim(), Username = username, Password = password });
        }

        foreach (var p in proxies ?? [])
        {
            if (!string.IsNullOrWhiteSpace(p.Url) && !all.Any(a => string.Equals(a.Url, p.Url.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                all.Add(new ProxyEndpoint { Url = p.Url.Trim(), Username = p.Username, Password = p.Password });
            }
        }

        return all;
    }
}
