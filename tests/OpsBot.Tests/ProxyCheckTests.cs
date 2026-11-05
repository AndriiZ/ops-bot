using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpsBot.Chat;
using OpsBot.Networking;

namespace OpsBot.Tests;

/// <summary>/proxy: an administrator examines the proxies now (the buttons and the commands are in <see cref="BotTests"/>).</summary>
public class ProxyCheckTests
{
    private const string BotUrl = "https://bot.example.test/telegram/webhook";

    [Fact]
    public void Report_shows_each_proxy_and_the_proxy_in_use()
    {
        Assert.Equal(Texts.Uk.NoProxies, Cards.ProxyReport(Texts.Uk, []).Text);

        var report = Cards.ProxyReport(Texts.Uk,
        [
            new("10.0.0.1:1080", [new(ProxyCheckStep.Connect, new Failure("проксі не відповідає за 20 с", "the proxy does not answer in 20 s"))]),
            new("10.0.0.2:1080", [new(ProxyCheckStep.Connect, null), new(ProxyCheckStep.Bot, null)]),
        ]).Text;

        Assert.Contains("❌ <b>1.</b> <code>10.0.0.1:1080</code> (головний)\n    ❌ з'єднання й вхід: проксі не відповідає за 20 с\n    ⏭ Інші перевірки пропущено.", report, StringComparison.Ordinal);
        Assert.Contains("✅ <b>2.</b> <code>10.0.0.2:1080</code> (резервний)\n    ✅ з'єднання й вхід\n    ✅ бот ззовні (вебхук)", report, StringComparison.Ordinal);
        Assert.EndsWith("йде через резервний (10.0.0.2:1080).", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Report_in_english_and_with_a_main_proxy_that_works()
    {
        var report = Cards.ProxyReport(Texts.En,
        [
            new("10.0.0.1:1080", [new(ProxyCheckStep.Connect, null), new(ProxyCheckStep.Bot, Failure.Same("HTTP 502 Bad Gateway"))]),
        ]).Text;

        Assert.Contains("⚠️ <b>1.</b> <code>10.0.0.1:1080</code> (main)\n    ✅ connection and login\n    ❌ the bot from outside (webhook): HTTP 502 Bad Gateway", report, StringComparison.Ordinal);
        Assert.EndsWith("No proxy works fully: the check of the bot from outside may not work.", report, StringComparison.Ordinal);

        var ok = Cards.ProxyReport(Texts.En, [new("10.0.0.1:1080", [new(ProxyCheckStep.Connect, null), new(ProxyCheckStep.Bot, null)])]).Text;
        Assert.EndsWith("The check of the bot from outside goes through the main proxy.", ok, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Checker_examines_each_proxy_through_this_proxy_only()
    {
        var probe = new FakeProbe();
        probe.Failures["10.0.0.3:1080"] = new("проксі не прийняв логін або пароль", "the proxy did not accept the user name or password");
        var reachability = new FakeHandler { Next = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized) };
        var checker = Create(probe, reachability, new Dictionary<string, string?>
        {
            ["Reachability:Url"] = BotUrl,
            ["Reachability:Proxy"] = "socks5://10.0.0.1:1080",
            ["Reachability:Proxies:0:Url"] = "socks5://10.0.0.3:1080",
        });

        var results = await checker.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["10.0.0.1:1080", "10.0.0.3:1080"], results.Select(r => r.Address));
        Assert.Equal([new ProxyStepResult(ProxyCheckStep.Connect, null), new ProxyStepResult(ProxyCheckStep.Bot, null)], results[0].Steps);
        var failed = Assert.Single(results[1].Steps);
        Assert.Equal(ProxyCheckStep.Connect, failed.Step);
        Assert.Equal("проксі не прийняв логін або пароль", failed.Failure?.Uk);

        // The request goes only through the main proxy: the second proxy did not pass the login.
        var request = Assert.Single(reachability.Requests);
        Assert.Equal((HttpMethod.Post, new Uri(BotUrl)), (request.Method, request.RequestUri));
        Assert.True(request.Options.TryGetValue(ProxyFailoverHandler.OnlyProxy, out var used));
        Assert.Equal("socks5://10.0.0.1:1080", used);
    }

    [Fact]
    public async Task A_wrong_answer_of_the_bot_is_a_failure_and_401_is_not()
    {
        var reachability = new FakeHandler { Next = _ => new HttpResponseMessage(HttpStatusCode.BadGateway) };
        var checker = Create(new FakeProbe(), reachability, new Dictionary<string, string?>
        {
            ["Reachability:Url"] = BotUrl,
            ["Reachability:Proxy"] = "socks5://10.0.0.1:1080",
        });

        var result = Assert.Single(await checker.CheckAsync(TestContext.Current.CancellationToken));
        Assert.False(result.Works);
        Assert.Contains("HTTP 502", result.Steps[1].Failure?.En, StringComparison.Ordinal);

        reachability.Next = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);
        Assert.True(Assert.Single(await checker.CheckAsync(TestContext.Current.CancellationToken)).Works);
    }

    [Fact]
    public async Task Checker_without_proxies_gives_no_results()
    {
        var checker = Create(new FakeProbe(), new FakeHandler(), new Dictionary<string, string?> { ["Reachability:Url"] = BotUrl });

        Assert.Empty(await checker.CheckAsync(TestContext.Current.CancellationToken));
    }

    private static ProxyChecker Create(FakeProbe probe, FakeHandler reachability, Dictionary<string, string?> settings)
    {
        var options = ReachabilityMonitorTests.Options(settings);
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<ReachabilityOptions>>(Microsoft.Extensions.Options.Options.Create(options));
        services.AddSingleton<IProxyProbe>(probe);
        services.AddSingleton<ProxyChecker>();
        services.AddHttpClient(ReachabilityMonitor.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => reachability);
        return services.BuildServiceProvider().GetRequiredService<ProxyChecker>();
    }

    private sealed class FakeProbe : IProxyProbe
    {
        public Dictionary<string, Failure> Failures { get; } = [];

        public Task<Failure?> CheckAsync(ProxyEndpoint proxy, CancellationToken cancellationToken) =>
            Task.FromResult(Failures.GetValueOrDefault(proxy.Address));
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Next { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.OK);

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            return Task.FromResult(Next(request));
        }
    }
}
