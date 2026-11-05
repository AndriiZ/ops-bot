using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using OpsBot.Chat;
using OpsBot.Networking;
using OpsBot.Services;
using Telegram.Bot;

namespace OpsBot;

public static partial class ServiceCollectionExtensions
{
    public static IServiceCollection AddOpsBot(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<BotOptions>()
            .Bind(configuration.GetSection(BotOptions.Section))
            .Validate(o => o.Token.Length > 0, "Bot:Token is necessary.")
            .Validate(o => SecretPattern().IsMatch(o.WebhookSecret), "Bot:WebhookSecret: 1–256 characters A-Z, a-z, 0-9, _ and -.")
            .Validate(o => o.AdminIds.Length > 0, "Bot:AdminIds: at least one Telegram user ID.")
            .ValidateOnStart();
        services.AddOptions<OpsOptions>().Bind(configuration.GetSection(OpsOptions.Section));
        services.AddOptions<GitHubOptions>()
            .Bind(configuration.GetSection(GitHubOptions.Section))
            .Validate(o => o.WebhookSecret.Length is 0 or >= 32, "GitHub:WebhookSecret: at least 32 characters (openssl rand -hex 32) or empty to turn the webhook off.")
            .ValidateOnStart();
        // The check from outside goes to the public address of the bot through the proxies on another server.
        services.AddOptions<ReachabilityOptions>()
            .Bind(configuration.GetSection(ReachabilityOptions.Section))
            .PostConfigure<IOptions<BotOptions>>((o, bot) => o.Url = string.IsNullOrWhiteSpace(o.Url) ? bot.Value.WebhookUrl : o.Url);

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ITelegramBotClient>(provider => CreateBot(provider.GetRequiredService<IOptions<BotOptions>>().Value));
        services.AddHttpClient(ServiceInspector.HttpClientName, (provider, http) =>
            http.Timeout = provider.GetRequiredService<IOptions<OpsOptions>>().Value.HealthTimeout);
        services.AddHttpClient(ReachabilityMonitor.HttpClientName, http => http.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(provider =>
                ProxyHttpHandler.Create(provider.GetRequiredService<IOptions<ReachabilityOptions>>().Value.AllProxies(), "Reachability:Proxies",
                    provider.GetRequiredService<TimeProvider>()));

        services.AddSingleton<ISystemCommands, SystemCommands>();
        services.AddSingleton<ServiceCatalog>();
        services.AddSingleton<ServiceInspector>();
        services.AddSingleton<ChangeReader>();
        services.AddSingleton<DeployRequests>();
        services.AddSingleton<ReportedArtifacts>();
        services.AddSingleton<IHostStats, HostStats>();
        services.AddSingleton<AdminLanguages>();
        services.AddSingleton<MenuVersions>();
        services.AddSingleton<Notifier>();
        services.AddSingleton<IProxyProbe, ProxyProbe>();
        services.AddSingleton<ProxyChecker>();
        services.AddSingleton<IProxyCheck, ProxyCheckRunner>();
        services.AddSingleton<ReachabilityMonitor>();
        services.AddSingleton<ReleaseAnnouncements>();
        services.AddSingleton<BotHandler>();
        services.AddSingleton<UpdateQueue>();
        services.AddSingleton<WebhookStatus>();

        services.AddHostedService<UpdateWorker>();
        services.AddHostedService<WebhookRegistrar>();
        services.AddHostedService<ResultWatcher>();
        services.AddHostedService<ServiceMonitor>();
        services.AddHostedService<ReachabilityWorker>();
        services.AddHostedService<LifecycleNotifier>();
        return services;
    }

    private static TelegramBotClient CreateBot(BotOptions options)
    {
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
        if (!string.IsNullOrWhiteSpace(options.Proxy))
        {
            handler.Proxy = new WebProxy(options.Proxy);
            handler.UseProxy = true;
        }

        return new TelegramBotClient(options.Token, new HttpClient(handler));
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,256}$")]
    private static partial Regex SecretPattern();
}
