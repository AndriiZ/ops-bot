using OpsBot.Networking;

namespace OpsBot;

/// <summary>The settings of Telegram (section <c>Bot</c>).</summary>
public sealed class BotOptions
{
    public const string Section = "Bot";

    /// <summary>The token from @BotFather.</summary>
    public string Token { get; set; } = "";

    /// <summary>The public HTTPS address of <c>POST /telegram/webhook</c>. Empty: the bot does not register the webhook.</summary>
    public string WebhookUrl { get; set; } = "";

    /// <summary>The value of the header X-Telegram-Bot-Api-Secret-Token: 1–256 characters A-Z, a-z, 0-9, _ and -.</summary>
    public string WebhookSecret { get; set; } = "";

    /// <summary>The Telegram user IDs that manage the services. Other users get no access.</summary>
    public long[] AdminIds { get; set; } = [];

    /// <summary>Optional proxy for the Bot API, for example <c>socks5://127.0.0.1:1080</c>.</summary>
    public string? Proxy { get; set; }

    /// <summary>Send a message to the administrators when the bot starts and stops (the tests do not do this).</summary>
    public bool NotifyLifecycle { get; set; } = true;
}

/// <summary>The services on this host (section <c>Ops</c>, README.md §2).</summary>
public sealed class OpsOptions
{
    public const string Section = "Ops";

    /// <summary>The directory with the services: <c>&lt;root&gt;/&lt;id&gt;/{app,v*,data,configs,artifacts,bin}</c>.</summary>
    public string ServicesRoot { get; set; } = "/opt";

    /// <summary>The ids of the services that the bot manages, one in a line. Root owns the file: ops-runner reads it too.</summary>
    public string ServicesFile { get; set; } = "/opt/ops-bot/configs/services";

    /// <summary>The requests for ops-runner. The bot writes them; ops-runner (root) removes them.</summary>
    public string RequestsDirectory { get; set; } = "/opt/ops-bot/data/requests";

    /// <summary>The results of ops-runner: <c>&lt;id&gt;.log</c> and <c>&lt;id&gt;.done</c>.</summary>
    public string ResultsDirectory { get; set; } = "/opt/ops-bot/data/results";

    /// <summary>The state of the bot: the waiting requests, the languages, the reported artifacts.</summary>
    public string StateDirectory { get; set; } = "/opt/ops-bot/data/state";

    /// <summary>The time zone of the dates in the messages.</summary>
    public string TimeZone { get; set; } = "Europe/Kyiv";

    /// <summary>The interval of the checks: health and new artifacts.</summary>
    public TimeSpan MonitorInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The number of failed health checks one after the other before an alert.</summary>
    public int HealthFailuresToAlert { get; set; } = 3;

    /// <summary>The time limit of one health request.</summary>
    public TimeSpan HealthTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>A request without a result after this time is lost (ops-runner stops a deploy after 30 minutes).</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromMinutes(40);
}

/// <summary>
/// The check of the bot from outside (section <c>Reachability</c>, <see cref="Chat.ReachabilityMonitor"/>). The request goes through a proxy
/// on another server, thus it examines all the path: DNS, the public address, the firewall, nginx and the application.
/// Without a proxy, the check is off: a request from the host to its own address does not show the problems outside.
/// </summary>
public sealed class ReachabilityOptions
{
    public const string Section = "Reachability";

    public bool Enabled { get; set; } = true;

    /// <summary>The public address to examine. Empty: <c>Bot:WebhookUrl</c>.</summary>
    public string? Url { get; set; }

    /// <summary>The main proxy, for example <c>socks5://10.147.17.1:1080</c>.</summary>
    public string? Proxy { get; set; }

    public string? ProxyUsername { get; set; }

    public string? ProxyPassword { get; set; }

    /// <summary>The reserve proxies, in the order of priority after <see cref="Proxy"/>. The check goes through the first proxy that works.</summary>
    public List<ProxyEndpoint> Proxies { get; set; } = [];

    /// <summary>All the proxies in the order of priority: <see cref="Proxy"/> first, then <see cref="Proxies"/>.</summary>
    public IReadOnlyList<ProxyEndpoint> AllProxies() => ProxyEndpoint.Merge(Proxy, ProxyUsername, ProxyPassword, Proxies);

    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(5);

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>The number of failed checks one after another before the message. One failure can be a short network problem.</summary>
    public int FailuresBeforeAlert { get; set; } = 2;

    /// <summary>While the bot stays unavailable, the message comes again after this period.</summary>
    public TimeSpan RepeatAlertAfter { get; set; } = TimeSpan.FromHours(3);

    /// <summary>
    /// After this number of failures of one proxy in <see cref="ProxyFailureWindow"/>, the administrators get a message.
    /// The check goes through the next proxy. If no proxy works, the bot check stops until a proxy works again.
    /// </summary>
    public int ProxyFailuresBeforeAlert { get; set; } = 2;

    public TimeSpan ProxyFailureWindow { get; set; } = TimeSpan.FromHours(3);

    public bool IsActive => Enabled && !string.IsNullOrWhiteSpace(Url) && AllProxies().Count > 0;
}

/// <summary>
/// The GitHub webhook (section <c>GitHub</c>, <c>POST /github/webhook</c>): when GitHub Actions publishes a release, the bot tells
/// the administrators. The bot token stays on the host; GitHub keeps only the webhook secret.
/// </summary>
public sealed class GitHubOptions
{
    public const string Section = "GitHub";

    /// <summary>The secret of the repository webhook (the HMAC-SHA256 signature). Empty: the endpoint is off.</summary>
    public string WebhookSecret { get; set; } = "";

    /// <summary>owner/repo. If it has a value, the bot ignores the events of other repositories, except the GITHUB_REPO of the services.</summary>
    public string Repository { get; set; } = "";
}
