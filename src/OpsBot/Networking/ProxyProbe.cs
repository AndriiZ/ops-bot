using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Options;

namespace OpsBot.Networking;

/// <summary>Examines that a proxy of <see cref="Chat.ReachabilityMonitor"/> works. Returns null if it works, else the reason.</summary>
internal interface IProxyProbe
{
    Task<Failure?> CheckAsync(ProxyEndpoint proxy, CancellationToken cancellationToken);
}

/// <summary>
/// Connects to the proxy. For SOCKS5, it also does the greeting and the login (RFC 1928, RFC 1929),
/// but it does not ask the proxy to connect to a destination. Thus a failure here is a failure of the proxy, not of the bot.
/// </summary>
internal sealed class ProxyProbe(IOptions<ReachabilityOptions> options) : IProxyProbe
{
    private const byte Socks5 = 5;
    private const byte NoAuth = 0;
    private const byte UserPassword = 2;
    private const byte NoAcceptableMethod = 0xFF;

    public async Task<Failure?> CheckAsync(ProxyEndpoint proxy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        var config = options.Value;
        if (!Uri.TryCreate(proxy.Url, UriKind.Absolute, out var uri))
        {
            return new Failure("неправильна адреса проксі", "the proxy address is not correct");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(config.Timeout);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(uri.Host, uri.Port, timeout.Token);
            if (uri.Scheme != "socks5")
            {
                return null;
            }

            var stream = client.GetStream();
            var withLogin = !string.IsNullOrEmpty(proxy.Username);
            await stream.WriteAsync(new byte[] { Socks5, 1, withLogin ? UserPassword : NoAuth }, timeout.Token);
            var reply = new byte[2];
            await stream.ReadExactlyAsync(reply, timeout.Token);
            if (reply[0] != Socks5 || reply[1] == NoAcceptableMethod)
            {
                return new Failure("проксі не приймає цей спосіб входу", "the proxy does not accept this login method");
            }

            if (reply[1] != UserPassword)
            {
                return null;
            }

            var user = Encoding.UTF8.GetBytes(proxy.Username ?? "");
            var password = Encoding.UTF8.GetBytes(proxy.Password ?? "");
            if (user.Length > 255 || password.Length > 255)
            {
                return new Failure("задовгий логін або пароль проксі", "the proxy user name or password is too long");
            }

            byte[] login = [1, (byte)user.Length, .. user, (byte)password.Length, .. password];
            await stream.WriteAsync(login, timeout.Token);
            await stream.ReadExactlyAsync(reply, timeout.Token);
            return reply[1] == 0 ? null : new Failure("проксі не прийняв логін або пароль", "the proxy did not accept the user name or password");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Failure(
                $"проксі не відповідає за {config.Timeout.TotalSeconds:0} с",
                $"the proxy does not answer in {config.Timeout.TotalSeconds:0} s");
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            return ex is EndOfStreamException
                ? new Failure("проксі закрив з'єднання", "the proxy closed the connection")
                : Failure.FromException(ex);
        }
    }
}
