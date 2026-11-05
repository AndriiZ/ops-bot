using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using OpsBot.Chat;
using OpsBot.Networking;
using Telegram.Bot;

namespace OpsBot.Tests;

public sealed class ReachabilityMonitorTests : IDisposable
{
    private const long Admin = 1;
    private const string Url = "https://bot.example.test/telegram/webhook";

    private readonly HostLayout host = new();

    public void Dispose() => host.Dispose();

    [Fact]
    public async Task Available_bot_gives_no_message()
    {
        var (monitor, telegram, handler, _, _) = Create();
        handler.Next = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);

        await monitor.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Empty(telegram.SentTo(Admin));
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri(Url), request.RequestUri);
        Assert.False(request.Headers.Contains("X-Telegram-Bot-Api-Secret-Token"));
    }

    [Fact]
    public async Task Alert_after_two_failures_repeat_after_period_and_message_at_recovery()
    {
        var (monitor, telegram, handler, time, _) = Create();
        var ct = TestContext.Current.CancellationToken;
        handler.Next = _ => throw new HttpRequestException("Couldn't connect to server", new IOException("Connection refused"));

        // One failure can be a short network problem.
        await monitor.CheckAsync(ct);
        Assert.Empty(telegram.SentTo(Admin));

        time.Advance(TimeSpan.FromMinutes(5));
        await monitor.CheckAsync(ct);
        var alert = Assert.Single(telegram.SentTo(Admin)).Text;
        Assert.Contains("Бот недоступний ззовні", alert, StringComparison.Ordinal);
        Assert.Contains("Couldn't connect to server → Connection refused", alert, StringComparison.Ordinal);
        Assert.Contains(Url, alert, StringComparison.Ordinal);

        // No more messages until the repeat period.
        time.Advance(TimeSpan.FromMinutes(5));
        handler.Next = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);
        await monitor.CheckAsync(ct);
        Assert.Single(telegram.SentTo(Admin));

        time.Advance(TimeSpan.FromHours(3));
        await monitor.CheckAsync(ct);
        Assert.Equal(2, telegram.SentTo(Admin).Count);
        Assert.Contains("HTTP 502", telegram.SentTo(Admin).Last().Text, StringComparison.Ordinal);

        time.Advance(TimeSpan.FromMinutes(5));
        handler.Next = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);
        await monitor.CheckAsync(ct);
        var recovered = telegram.SentTo(Admin).Last().Text;
        Assert.StartsWith("✅ Бот знову доступний ззовні", recovered, StringComparison.Ordinal);
        Assert.Contains("3 год 15 хв", recovered, StringComparison.Ordinal);

        // A short failure after the recovery gives no message.
        handler.Next = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);
        await monitor.CheckAsync(ct);
        handler.Next = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);
        await monitor.CheckAsync(ct);
        Assert.Equal(3, telegram.SentTo(Admin).Count);
    }

    [Fact]
    public async Task The_message_comes_in_the_language_of_the_administrator()
    {
        var (monitor, telegram, handler, time, languages) = Create(o => o.FailuresBeforeAlert = 1);
        var ct = TestContext.Current.CancellationToken;
        languages.Set(Admin, Language.En);
        handler.Next = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);

        await monitor.CheckAsync(ct);
        var alert = Assert.Single(telegram.SentTo(Admin)).Text;
        Assert.Contains("The bot is not available from outside", alert, StringComparison.Ordinal);
        Assert.Contains("HTTP 502", alert, StringComparison.Ordinal);

        time.Advance(new TimeSpan(2, 5, 0));
        handler.Next = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);
        await monitor.CheckAsync(ct);
        Assert.Contains("unavailable for about 2 h 5 min", telegram.SentTo(Admin).Last().Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timeout_is_a_failure()
    {
        var (monitor, telegram, handler, _, _) = Create(o => o.FailuresBeforeAlert = 1);
        handler.Next = _ => throw new TaskCanceledException();

        await monitor.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Contains("немає відповіді за 20 с", Assert.Single(telegram.SentTo(Admin)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Proxy_down_two_times_in_window_pauses_bot_check_until_proxy_works()
    {
        var proxy = new FakeProxy { Failure = "Connection refused" };
        var (monitor, telegram, handler, time, _) = Create(proxy: proxy);
        var ct = TestContext.Current.CancellationToken;

        // A proxy failure is not a failure of the bot: no request to the bot, no message.
        await monitor.CheckAsync(ct);
        Assert.Empty(handler.Requests);
        Assert.Empty(telegram.SentTo(Admin));

        time.Advance(TimeSpan.FromHours(2));
        await monitor.CheckAsync(ct);
        var alert = Assert.Single(telegram.SentTo(Admin)).Text;
        Assert.Contains("Проксі 10.0.0.1:1080 недоступний", alert, StringComparison.Ordinal);
        Assert.Contains("Connection refused", alert, StringComparison.Ordinal);
        Assert.Contains("призупинено", alert, StringComparison.Ordinal);

        // While the proxy does not work, only the proxy is examined, and no more messages come.
        time.Advance(TimeSpan.FromHours(5));
        await monitor.CheckAsync(ct);
        Assert.Empty(handler.Requests);
        Assert.Single(telegram.SentTo(Admin));

        proxy.Failure = null;
        await monitor.CheckAsync(ct);
        Assert.StartsWith("✅ Проксі 10.0.0.1:1080 знову доступний", telegram.SentTo(Admin).Last().Text, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Main_proxy_down_check_goes_through_reserve_proxy()
    {
        var proxy = new FakeProxy();
        proxy.Failures["10.0.0.1:1080"] = "Connection refused";
        var (monitor, telegram, handler, time, _) = Create(
            o => o.Proxies = [new ProxyEndpoint { Url = "socks5://10.0.0.2:1080" }, new ProxyEndpoint { Url = "socks5://10.0.0.3:1080" }],
            proxy);
        var ct = TestContext.Current.CancellationToken;

        // The bot is examined through the first proxy that works.
        await monitor.CheckAsync(ct);
        var request = Assert.Single(handler.Requests);
        Assert.True(request.Options.TryGetValue(ProxyFailoverHandler.OnlyProxy, out var used));
        Assert.Equal("socks5://10.0.0.2:1080", used);
        Assert.Empty(telegram.SentTo(Admin));

        time.Advance(TimeSpan.FromMinutes(5));
        await monitor.CheckAsync(ct);
        var alert = Assert.Single(telegram.SentTo(Admin)).Text;
        Assert.Contains("Проксі 10.0.0.1:1080 недоступний", alert, StringComparison.Ordinal);
        Assert.Contains("йде через проксі 10.0.0.2:1080", alert, StringComparison.Ordinal);
        Assert.Equal(2, handler.Requests.Count);

        // The main proxy works again: the check goes through it.
        proxy.Failures.Clear();
        await monitor.CheckAsync(ct);
        Assert.Equal("✅ Проксі 10.0.0.1:1080 знову доступний.", telegram.SentTo(Admin).Last().Text);
        Assert.True(handler.Requests.Last().Options.TryGetValue(ProxyFailoverHandler.OnlyProxy, out used));
        Assert.Equal("socks5://10.0.0.1:1080", used);
    }

    [Fact]
    public async Task Proxy_failures_far_apart_give_no_message()
    {
        var proxy = new FakeProxy { Failure = "Connection refused" };
        var (monitor, telegram, handler, time, _) = Create(proxy: proxy);
        var ct = TestContext.Current.CancellationToken;

        await monitor.CheckAsync(ct);
        proxy.Failure = null;
        time.Advance(TimeSpan.FromHours(2));
        await monitor.CheckAsync(ct);
        proxy.Failure = "Connection refused";
        time.Advance(TimeSpan.FromHours(2));
        await monitor.CheckAsync(ct);

        Assert.Empty(telegram.SentTo(Admin));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void Url_and_proxy_come_from_the_settings()
    {
        var options = Options(new Dictionary<string, string?>
        {
            ["Bot:WebhookUrl"] = Url,
            ["Reachability:Proxy"] = "socks5://10.0.0.1:1080",
            ["Reachability:ProxyUsername"] = "user",
            ["Reachability:ProxyPassword"] = "secret",
        });

        Assert.Equal(Url, options.Url);
        var proxy = Assert.Single(options.AllProxies());
        Assert.Equal("socks5://10.0.0.1:1080", proxy.Url);
        Assert.Equal("user", proxy.Username);
        Assert.True(options.IsActive);
    }

    [Fact]
    public void Reserve_proxies_come_after_main_proxy()
    {
        var options = Options(new Dictionary<string, string?>
        {
            ["Bot:WebhookUrl"] = Url,
            ["Reachability:Proxy"] = "socks5://10.0.0.1:1080",
            ["Reachability:Proxies:0:Url"] = "socks5://10.0.0.2:1080",
            ["Reachability:Proxies:0:Username"] = "user2",
            ["Reachability:Proxies:1:Url"] = "socks5://10.0.0.3:1080",
        });

        Assert.Equal(["10.0.0.1:1080", "10.0.0.2:1080", "10.0.0.3:1080"], options.AllProxies().Select(p => p.Address));
        Assert.Equal("user2", options.AllProxies()[1].Username);
        Assert.True(options.IsActive);
    }

    [Fact]
    public void Own_address_has_priority_and_no_proxy_turns_the_check_off()
    {
        var own = Options(new Dictionary<string, string?>
        {
            ["Bot:WebhookUrl"] = Url,
            ["Reachability:Url"] = "https://other.example.test/telegram/webhook",
            ["Reachability:Proxy"] = "socks5://10.0.0.2:1080",
        });
        Assert.Equal("https://other.example.test/telegram/webhook", own.Url);

        Assert.False(Options(new Dictionary<string, string?> { ["Bot:WebhookUrl"] = Url }).IsActive);
        Assert.False(Options(new Dictionary<string, string?>
        {
            ["Bot:WebhookUrl"] = Url,
            ["Reachability:Proxy"] = "socks5://10.0.0.1:1080",
            ["Reachability:Enabled"] = "false",
        }).IsActive);
    }

    internal static ReachabilityOptions Options(Dictionary<string, string?> settings)
    {
        var all = new Dictionary<string, string?>
        {
            ["Bot:Token"] = "123456:TEST",
            ["Bot:WebhookSecret"] = "test-secret",
            ["Bot:AdminIds:0"] = Admin.ToString(),
        };
        foreach (var (key, value) in settings)
        {
            all[key] = value;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOpsBot(new ConfigurationBuilder().AddInMemoryCollection(all).Build());
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<ReachabilityOptions>>().Value;
    }

    private (ReachabilityMonitor Monitor, FakeBotApi Telegram, FakeHandler Handler, FakeTimeProvider Time, AdminLanguages Languages) Create(
        Action<ReachabilityOptions>? configure = null, FakeProxy? proxy = null)
    {
        var telegram = new FakeBotApi();
        var handler = new FakeHandler();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 5, 6, 40, 0, TimeSpan.Zero));
        var services = new ServiceCollection();
        services.AddHttpClient(ReachabilityMonitor.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        var provider = services.BuildServiceProvider();

        var languages = new AdminLanguages(Microsoft.Extensions.Options.Options.Create(new OpsOptions { StateDirectory = host.State }));
        var notifier = new Notifier(
            new TelegramBotClient("123456:TEST", new HttpClient(telegram)),
            Microsoft.Extensions.Options.Options.Create(new BotOptions { AdminIds = [Admin] }),
            languages,
            NullLogger<Notifier>.Instance);
        var options = new ReachabilityOptions { Url = Url, Proxy = "socks5://10.0.0.1:1080" };
        configure?.Invoke(options);
        var monitor = new ReachabilityMonitor(
            provider.GetRequiredService<IHttpClientFactory>(),
            proxy ?? new FakeProxy(),
            notifier,
            time,
            Microsoft.Extensions.Options.Options.Create(options),
            NullLogger<ReachabilityMonitor>.Instance);
        return (monitor, telegram, handler, time, languages);
    }

    private sealed class FakeProxy : IProxyProbe
    {
        /// <summary>The failure of all the proxies.</summary>
        public string? Failure { get; set; }

        /// <summary>The failures of separate proxies by «host:port».</summary>
        public Dictionary<string, string> Failures { get; } = [];

        public Task<Networking.Failure?> CheckAsync(ProxyEndpoint proxy, CancellationToken cancellationToken)
        {
            var text = Failure ?? Failures.GetValueOrDefault(proxy.Address);
            return Task.FromResult<Networking.Failure?>(text is null ? null : Networking.Failure.Same(text));
        }
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Next { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Next(request));
        }
    }
}
