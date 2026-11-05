using System.Net;
using System.Net.Sockets;
using System.Text;
using OpsBot.Networking;

namespace OpsBot.Tests;

/// <summary>The SOCKS5 greeting and login against a small local SOCKS5 server.</summary>
public class ProxyProbeTests
{
    [Fact]
    public async Task Socks5_proxy_with_correct_login_works()
    {
        using var server = new FakeSocks5Server("user", "secret");

        Assert.Null(await Probe().CheckAsync(Endpoint(server.Port, "user", "secret"), TestContext.Current.CancellationToken));
        Assert.Equal("user:secret", await server.ReceivedLogin);
    }

    [Fact]
    public async Task Wrong_password_is_a_proxy_failure()
    {
        using var server = new FakeSocks5Server("user", "secret");

        var failure = await Probe().CheckAsync(Endpoint(server.Port, "user", "wrong"), TestContext.Current.CancellationToken);

        Assert.Equal("проксі не прийняв логін або пароль", failure?.Uk);
        Assert.Equal("the proxy did not accept the user name or password", failure?.En);
    }

    [Fact]
    public async Task Closed_port_is_a_proxy_failure()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        Assert.NotNull(await Probe().CheckAsync(Endpoint(port, "user", "secret"), TestContext.Current.CancellationToken));
    }

    private static ProxyProbe Probe() =>
        new(Microsoft.Extensions.Options.Options.Create(new ReachabilityOptions { Timeout = TimeSpan.FromSeconds(5) }));

    private static ProxyEndpoint Endpoint(int port, string user, string password) =>
        new() { Url = $"socks5://127.0.0.1:{port}", Username = user, Password = password };

    /// <summary>Accepts one client: the greeting with the method «user name and password», then the login (RFC 1929).</summary>
    private sealed class FakeSocks5Server : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);

        public FakeSocks5Server(string user, string password)
        {
            listener.Start();
            ReceivedLogin = ServeAsync(user, password);
        }

        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public Task<string> ReceivedLogin { get; }

        public void Dispose() => listener.Stop();

        private async Task<string> ServeAsync(string user, string password)
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var greeting = new byte[3];
            await stream.ReadExactlyAsync(greeting);
            await stream.WriteAsync(new byte[] { 5, 2 });

            var head = new byte[2];
            await stream.ReadExactlyAsync(head);
            var name = new byte[head[1]];
            await stream.ReadExactlyAsync(name);
            var length = new byte[1];
            await stream.ReadExactlyAsync(length);
            var pass = new byte[length[0]];
            await stream.ReadExactlyAsync(pass);

            var login = $"{Encoding.UTF8.GetString(name)}:{Encoding.UTF8.GetString(pass)}";
            await stream.WriteAsync(new byte[] { 1, (byte)(login == $"{user}:{password}" ? 0 : 1) });
            return login;
        }
    }
}
