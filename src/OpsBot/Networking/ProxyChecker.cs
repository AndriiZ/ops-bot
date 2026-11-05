using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using OpsBot.Chat;

namespace OpsBot.Networking;

/// <summary>The steps of the check of one proxy.</summary>
internal enum ProxyCheckStep
{
    /// <summary>The connection to the proxy and the login.</summary>
    Connect,

    /// <summary>A request to the public address of the bot through this proxy (the check from outside).</summary>
    Bot,
}

/// <summary>The result of one step. Null <paramref name="Failure"/>: the step is successful.</summary>
internal sealed record ProxyStepResult(ProxyCheckStep Step, Failure? Failure);

/// <summary>The result of one proxy. <paramref name="Address"/> is «host:port» without the login.</summary>
internal sealed record ProxyCheckResult(string Address, IReadOnlyList<ProxyStepResult> Steps)
{
    public bool Works => Steps.All(s => s.Failure is null);
}

/// <summary>
/// The check of the proxies by an administrator (/proxy). For each proxy of <see cref="ReachabilityOptions"/> in the order of priority:
/// the connection and the login (<see cref="IProxyProbe"/>), then a request to the public address of the bot through this proxy only.
/// The proxies go in parallel.
/// </summary>
internal sealed class ProxyChecker(IProxyProbe probe, IHttpClientFactory httpClients, IOptions<ReachabilityOptions> options)
{
    public async Task<IReadOnlyList<ProxyCheckResult>> CheckAsync(CancellationToken cancellationToken)
    {
        var proxies = options.Value.IsActive ? options.Value.AllProxies() : [];
        return await Task.WhenAll(proxies.Select(proxy => CheckAsync(proxy, cancellationToken)));
    }

    private async Task<ProxyCheckResult> CheckAsync(ProxyEndpoint proxy, CancellationToken cancellationToken)
    {
        var steps = new List<ProxyStepResult> { new(ProxyCheckStep.Connect, await probe.CheckAsync(proxy, cancellationToken)) };
        if (steps[0].Failure is null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, options.Value.Url)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            steps.Add(new(ProxyCheckStep.Bot, await SendAsync(request, proxy, cancellationToken)));
        }

        return new ProxyCheckResult(proxy.Address, steps);
    }

    /// <summary>Null: the answer is correct. Else the reason.</summary>
    private async Task<Failure?> SendAsync(HttpRequestMessage request, ProxyEndpoint proxy, CancellationToken cancellationToken)
    {
        var timeout = options.Value.Timeout;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            // A new connection: an old connection must not hide a problem.
            request.Headers.ConnectionClose = true;
            request.Options.Set(ProxyFailoverHandler.OnlyProxy, proxy.Url!);
            using var http = httpClients.CreateClient(ReachabilityMonitor.HttpClientName);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            return IsBotAnswer(response);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ReachabilityMonitor.NoAnswer(timeout);
        }
        catch (HttpRequestException ex)
        {
            return Failure.FromException(ex);
        }
    }

    /// <summary>The bot answers 401 to a request without the secret token: all the path works.</summary>
    internal static Failure? IsBotAnswer(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.Unauthorized || response.IsSuccessStatusCode
            ? null
            : Failure.Same($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
}
