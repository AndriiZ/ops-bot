using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using OpsBot.Networking;

namespace OpsBot.Tests;

/// <summary>The change to the next proxy when the main proxy does not work.</summary>
public class ProxyFailoverHandlerTests
{
    private const string Url = "https://bot.example.test/telegram/webhook";

    [Fact]
    public async Task Main_proxy_goes_first_and_next_proxy_after_failure()
    {
        var (client, main, reserve, _, failures) = Create();
        var ct = TestContext.Current.CancellationToken;

        using (var response = await client.GetAsync(Url, ct))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(1, main.Count);
        Assert.Equal(0, reserve.Count);

        main.Fail = true;
        using (var response = await client.GetAsync(Url, ct))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(2, main.Count);
        Assert.Equal(1, reserve.Count);
        Assert.Equal(["main:1080"], failures);
    }

    [Fact]
    public async Task Failed_proxy_waits_then_main_proxy_is_tried_again()
    {
        var (client, main, reserve, time, _) = Create();
        var ct = TestContext.Current.CancellationToken;
        main.Fail = true;
        (await client.GetAsync(Url, ct)).Dispose();
        main.Fail = false;

        // During the wait period, the reserve proxy goes first.
        (await client.GetAsync(Url, ct)).Dispose();
        Assert.Equal(1, main.Count);
        Assert.Equal(2, reserve.Count);

        time.Advance(ProxyFailoverHandler.DefaultRetryAfter);
        (await client.GetAsync(Url, ct)).Dispose();
        Assert.Equal(2, main.Count);
        Assert.Equal(2, reserve.Count);
    }

    [Fact]
    public async Task All_proxies_fail_gives_reasons_of_all()
    {
        var (client, main, reserve, _, _) = Create();
        main.Fail = true;
        reserve.Fail = true;

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(Url, TestContext.Current.CancellationToken));

        Assert.Contains("main:1080: Connection refused", ex.Message, StringComparison.Ordinal);
        Assert.Contains("reserve:1080: Connection refused", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Request_content_goes_again_through_next_proxy()
    {
        var (client, main, reserve, _, _) = Create();
        main.Fail = true;

        using var content = new StringContent("{\"a\":1}", Encoding.UTF8, "application/json");
        (await client.PostAsync(Url, content, TestContext.Current.CancellationToken)).Dispose();

        Assert.Equal("{\"a\":1}", reserve.LastBody);
        Assert.Equal("application/json", reserve.LastContentType);
    }

    [Fact]
    public async Task Only_proxy_option_uses_one_proxy_without_failover()
    {
        var (client, main, reserve, _, _) = Create();
        reserve.Fail = true;
        using var request = new HttpRequestMessage(HttpMethod.Get, Url);
        request.Options.Set(ProxyFailoverHandler.OnlyProxy, "socks5://reserve:1080");

        await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(request, TestContext.Current.CancellationToken));

        Assert.Equal(0, main.Count);
        Assert.Equal(1, reserve.Count);
    }

    private static (HttpClient Client, FakeProxyHandler Main, FakeProxyHandler Reserve, FakeTimeProvider Time, List<string> Failures) Create()
    {
        var main = new FakeProxyHandler();
        var reserve = new FakeProxyHandler();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 5, 9, 0, 0, TimeSpan.Zero));
        var failures = new List<string>();
        var handler = new ProxyFailoverHandler(
            [
                (new ProxyEndpoint { Url = "socks5://main:1080" }, main),
                (new ProxyEndpoint { Url = "socks5://reserve:1080" }, reserve),
            ],
            time,
            onFailure: (proxy, _) => failures.Add(proxy.Address));
        return (new HttpClient(handler), main, reserve, time, failures);
    }

    private sealed class FakeProxyHandler : HttpMessageHandler
    {
        public bool Fail { get; set; }
        public int Count { get; private set; }
        public string? LastBody { get; private set; }
        public string? LastContentType { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            if (Fail)
            {
                throw new HttpRequestException("Connection refused");
            }

            if (request.Content is not null)
            {
                LastBody = await request.Content.ReadAsStringAsync(cancellationToken);
                LastContentType = request.Content.Headers.ContentType?.MediaType;
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
