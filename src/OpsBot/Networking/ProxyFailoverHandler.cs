namespace OpsBot.Networking;

/// <summary>
/// Sends a request through the proxies in the order of priority. If the main proxy does not work, it uses the next one, and so on.
/// After a failure, the proxy waits <see cref="RetryAfter"/>: during this period the other proxies go first.
/// Then the handler tries the main proxy again. If all the proxies fail, the last error comes with the reasons of all the proxies.
/// The request option <see cref="OnlyProxy"/> sends the request through one proxy only, without the change to the next one.
/// </summary>
public sealed class ProxyFailoverHandler : HttpMessageHandler
{
    /// <summary>The URL of the proxy that must send the request (for example, the check of the bot through the proxy that works now).</summary>
    public static readonly HttpRequestOptionsKey<string> OnlyProxy = new("opsbot.only_proxy");

    public static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromMinutes(10);

    private readonly List<(ProxyEndpoint Proxy, HttpMessageInvoker Invoker)> proxies;
    private readonly DateTime?[] failedUntil;
    private readonly TimeProvider time;
    private readonly Action<ProxyEndpoint, string>? onFailure;
    private readonly Lock gate = new();

    /// <param name="proxies">The proxies and their handlers, the main proxy first. The handler disposes the inner handlers.</param>
    /// <param name="time">The clock of the wait period.</param>
    /// <param name="retryAfter">The wait period of a failed proxy.</param>
    /// <param name="onFailure">Receives the proxy and the reason after each failure (for the log).</param>
    public ProxyFailoverHandler(
        IReadOnlyList<(ProxyEndpoint Proxy, HttpMessageHandler Handler)> proxies,
        TimeProvider? time = null,
        TimeSpan? retryAfter = null,
        Action<ProxyEndpoint, string>? onFailure = null)
    {
        ArgumentNullException.ThrowIfNull(proxies);
        if (proxies.Count == 0)
        {
            throw new ArgumentException("At least one proxy is necessary.", nameof(proxies));
        }

        this.proxies = proxies.Select(p => (p.Proxy, new HttpMessageInvoker(p.Handler, disposeHandler: true))).ToList();
        failedUntil = new DateTime?[proxies.Count];
        this.time = time ?? TimeProvider.System;
        RetryAfter = retryAfter ?? DefaultRetryAfter;
        this.onFailure = onFailure;
    }

    public TimeSpan RetryAfter { get; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // A request message goes only once: each attempt sends a copy with the same content.
        var content = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var reasons = new List<string>();
        Exception? last = null;
        foreach (var index in Order(request))
        {
            var (proxy, invoker) = proxies[index];
            using var attempt = Copy(request, content);
            try
            {
                var response = await invoker.SendAsync(attempt, cancellationToken);
                SetFailed(index, null);
                return response;
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                var reason = Reason(ex);
                SetFailed(index, time.GetUtcNow().UtcDateTime + RetryAfter);
                onFailure?.Invoke(proxy, reason);
                reasons.Add($"{proxy.Address}: {reason}");
                last = ex;
            }
        }

        if (reasons.Count == 1)
        {
            throw last is HttpRequestException ? last : new HttpRequestException(reasons[0], last);
        }

        throw new HttpRequestException("No proxy worked. " + string.Join("; ", reasons), last);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var (_, invoker) in proxies)
            {
                invoker.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    /// <summary>The proxies without a recent failure in the order of priority, then the proxies with a recent failure.</summary>
    private List<int> Order(HttpRequestMessage request)
    {
        if (request.Options.TryGetValue(OnlyProxy, out var only))
        {
            var index = proxies.FindIndex(p => string.Equals(p.Proxy.Url, only, StringComparison.OrdinalIgnoreCase));
            return index >= 0 ? [index] : throw new InvalidOperationException($"There is no proxy {only}.");
        }

        var now = time.GetUtcNow().UtcDateTime;
        lock (gate)
        {
            var all = Enumerable.Range(0, proxies.Count).ToList();
            return [.. all.Where(i => failedUntil[i] is not { } until || until <= now), .. all.Where(i => failedUntil[i] is { } until && until > now)];
        }
    }

    private void SetFailed(int index, DateTime? until)
    {
        lock (gate)
        {
            failedUntil[index] = until;
        }
    }

    private static HttpRequestMessage Copy(HttpRequestMessage request, byte[]? content)
    {
        var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Version = request.Version, VersionPolicy = request.VersionPolicy };
        foreach (var header in request.Headers)
        {
            copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (content is not null)
        {
            copy.Content = new ByteArrayContent(content);
            foreach (var header in request.Content!.Headers)
            {
                copy.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        foreach (var option in request.Options)
        {
            ((IDictionary<string, object?>)copy.Options)[option.Key] = option.Value;
        }

        return copy;
    }

    /// <summary>The messages of the exception and its inner exceptions: «Couldn't connect … → Connection refused».</summary>
    public static string Reason(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        var parts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (!parts.Contains(e.Message))
            {
                parts.Add(e.Message);
            }
        }

        return string.Join(" → ", parts);
    }
}
