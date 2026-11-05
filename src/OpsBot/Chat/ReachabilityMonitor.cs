using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using OpsBot.Networking;

namespace OpsBot.Chat;

/// <summary>
/// Examines from outside that Telegram can send the updates to the bot. Telegram cannot tell the bot that the webhook
/// does not work (for example, nginx did not start after a restart of the host): the bot itself sends the requests to Telegram
/// and works as usual. Thus the monitor sends a POST without the secret token to the public webhook address through a proxy
/// on another server. The application answers 401: all the path works. After <see cref="ReachabilityOptions.FailuresBeforeAlert"/>
/// failures one after another, the administrators get a message, and one more message when the bot is available again.
/// Before each check, <see cref="IProxyProbe"/> examines all the proxies in the order of priority. A failure of a proxy is not a failure
/// of the bot: the check goes through the first proxy that works. After <see cref="ReachabilityOptions.ProxyFailuresBeforeAlert"/>
/// failures of one proxy in <see cref="ReachabilityOptions.ProxyFailureWindow"/>, the administrators get a message.
/// If no proxy works, the monitor examines only the proxies until one of them works again.
/// </summary>
internal sealed partial class ReachabilityMonitor(
    IHttpClientFactory httpClients,
    IProxyProbe proxyProbe,
    Notifier notifier,
    TimeProvider time,
    IOptions<ReachabilityOptions> options,
    ILogger<ReachabilityMonitor> logger)
{
    public const string HttpClientName = "reachability";

    private int failures;
    private DateTime? downSince;
    private DateTime? alertedAt;
    private readonly Dictionary<string, ProxyState> proxies = new(StringComparer.OrdinalIgnoreCase);
    private bool paused;

    public bool IsActive => options.Value.IsActive;

    /// <summary>One check. The messages go directly to the administrators.</summary>
    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        var config = options.Value;
        if (await SelectProxyAsync(config, cancellationToken) is not { } proxy)
        {
            return;
        }

        var failure = await ProbeAsync(config, proxy, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        if (failure is null)
        {
            if (alertedAt is not null && downSince is { } since)
            {
                LogRecovered(config.Url!);
                await notifier.BroadcastAsync(t => new Card(t.BotReachableAgain(t.Duration(now - since))), cancellationToken);
            }

            failures = 0;
            downSince = null;
            alertedAt = null;
            return;
        }

        failures++;
        downSince ??= now;
        LogFailed(config.Url!, failure.En, failures);
        if (failures < config.FailuresBeforeAlert || (alertedAt is { } alerted && now - alerted < config.RepeatAlertAfter))
        {
            return;
        }

        alertedAt = now;
        var down = now - downSince.Value;
        await notifier.BroadcastAsync(
            t => new Card(t.BotUnreachable(t.Duration(down), Html.Escape(config.Url!), Html.Escape(failure.For(t)), Html.Escape(proxy.Address))),
            cancellationToken);
    }

    /// <summary>
    /// Examines all the proxies and returns the first proxy that works (the main proxy if it works), or null: the bot check
    /// is not possible now. A message about a proxy comes after <see cref="ReachabilityOptions.ProxyFailuresBeforeAlert"/> failures
    /// in the window, and one more message when it works again.
    /// </summary>
    private async Task<ProxyEndpoint?> SelectProxyAsync(ReachabilityOptions config, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        ProxyEndpoint? selected = null;
        var recovered = new List<ProxyEndpoint>();
        var down = new List<(ProxyEndpoint Proxy, Failure Failure, int Count)>();
        foreach (var proxy in config.AllProxies())
        {
            if (!proxies.TryGetValue(proxy.Address, out var state))
            {
                state = new ProxyState();
                proxies[proxy.Address] = state;
            }

            var failure = await proxyProbe.CheckAsync(proxy, cancellationToken);
            if (failure is null)
            {
                if (state.Down)
                {
                    state.Down = false;
                    state.Failures.Clear();
                    LogProxyRecovered(proxy.Address);
                    recovered.Add(proxy);
                }

                selected ??= proxy;
                continue;
            }

            LogProxyFailed(proxy.Address, failure.En);
            if (state.Down)
            {
                continue;
            }

            state.Failures.Add(now);
            state.Failures.RemoveAll(t => now - t > config.ProxyFailureWindow);
            if (state.Failures.Count >= config.ProxyFailuresBeforeAlert)
            {
                state.Down = true;
                down.Add((proxy, failure, state.Failures.Count));
            }
        }

        var resumed = paused;
        foreach (var proxy in recovered)
        {
            await notifier.BroadcastAsync(t => new Card(t.ProxyReachableAgain(Html.Escape(proxy.Address), resumed)), cancellationToken);
        }

        foreach (var (proxy, failure, count) in down)
        {
            var next = selected?.Address;
            await notifier.BroadcastAsync(
                t => new Card(t.ProxyUnreachable(
                    Html.Escape(proxy.Address), count, t.Duration(config.ProxyFailureWindow), Html.Escape(failure.For(t)), next is null ? null : Html.Escape(next))),
                cancellationToken);
        }

        paused = selected is null;
        return selected;
    }

    /// <summary>Null: the bot is available. Else the reason.</summary>
    private async Task<Failure?> ProbeAsync(ReachabilityOptions config, ProxyEndpoint proxy, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(config.Timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, config.Url)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };

            // A new connection each time: an old connection must not hide a problem.
            request.Headers.ConnectionClose = true;

            // Only the proxy that works now: a failure here is a failure of the bot, not of a proxy.
            request.Options.Set(ProxyFailoverHandler.OnlyProxy, proxy.Url!);
            using var http = httpClients.CreateClient(HttpClientName);
            using var response = await http.SendAsync(request, timeout.Token);
            return response.StatusCode == HttpStatusCode.Unauthorized || response.IsSuccessStatusCode
                ? null
                : Failure.Same($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return NoAnswer(config.Timeout);
        }
        catch (HttpRequestException ex)
        {
            return Failure.FromException(ex);
        }
    }

    internal static Failure NoAnswer(TimeSpan timeout) =>
        new($"немає відповіді за {timeout.TotalSeconds:0} с", $"no answer in {timeout.TotalSeconds:0} s");

    private sealed class ProxyState
    {
        public List<DateTime> Failures { get; } = [];
        public bool Down { get; set; }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The bot is not available from outside ({Url}): {Reason}. Failed checks one after another: {Failures}")]
    private partial void LogFailed(string url, string reason, int failures);

    [LoggerMessage(Level = LogLevel.Information, Message = "The bot is available from outside again ({Url})")]
    private partial void LogRecovered(string url);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The proxy {Proxy} does not work: {Reason}")]
    private partial void LogProxyFailed(string proxy, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "The proxy {Proxy} works again")]
    private partial void LogProxyRecovered(string proxy);
}

/// <summary>Runs <see cref="ReachabilityMonitor"/> at each <see cref="ReachabilityOptions.Interval"/>.</summary>
internal sealed partial class ReachabilityWorker(
    ReachabilityMonitor monitor,
    TimeProvider time,
    IOptions<ReachabilityOptions> options,
    ILogger<ReachabilityWorker> logger) : BackgroundService
{
    /// <summary>After a restart of the host, nginx can start later than the bot.</summary>
    private static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!monitor.IsActive)
        {
            LogInactive();
            return;
        }

        await Task.Delay(StartDelay, time, stoppingToken);
        using var timer = new PeriodicTimer(options.Value.Interval, time);
        do
        {
            try
            {
                await monitor.CheckAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                LogCheckFailed(e);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The check from outside is off: there is no Reachability:Proxy or address")]
    private partial void LogInactive();

    [LoggerMessage(Level = LogLevel.Error, Message = "The check from outside failed")]
    private partial void LogCheckFailed(Exception exception);
}
