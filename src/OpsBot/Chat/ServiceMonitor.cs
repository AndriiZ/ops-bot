using Microsoft.Extensions.Options;
using OpsBot.Services;

namespace OpsBot.Chat;

/// <summary>
/// Each <see cref="OpsOptions.MonitorInterval"/>: an alert after <see cref="OpsOptions.HealthFailuresToAlert"/> failed
/// checks one after the other and a message on recovery; a message with the changes for each new artifact.
/// During a request for the service, the health of the service is not examined.
/// </summary>
internal sealed partial class ServiceMonitor(
    ServiceCatalog catalog,
    ServiceInspector inspector,
    ChangeReader changes,
    DeployRequests requests,
    ReportedArtifacts reported,
    Notifier notifier,
    IOptions<OpsOptions> options,
    TimeProvider time,
    ILogger<ServiceMonitor> logger) : BackgroundService
{
    private readonly Dictionary<string, int> failures = [];
    private readonly HashSet<string> down = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.MonitorInterval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await CheckAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogFailed(e);
            }
        }
    }

    internal async Task CheckAsync(CancellationToken cancellationToken)
    {
        var busy = requests.Pending().Select(p => p.Service).ToHashSet();
        foreach (var service in catalog.All())
        {
            var state = await inspector.InspectAsync(service, cancellationToken);
            var title = Html.Escape(service.Title);
            if (!busy.Contains(service.Id))
            {
                if (state.Ok)
                {
                    failures[service.Id] = 0;
                    if (down.Remove(service.Id))
                    {
                        await notifier.BroadcastAsync(t => new Card(t.Up(title)), cancellationToken);
                    }
                }
                else if ((failures[service.Id] = failures.GetValueOrDefault(service.Id) + 1) == options.Value.HealthFailuresToAlert)
                {
                    down.Add(service.Id);
                    await notifier.BroadcastAsync(t => new Card(t.Down(title, t.Health(state.Health))), cancellationToken);
                }
            }

            // During an update, the new artifact is not a news: ResultWatcher tells the result.
            if (state.NewArtifact is { } version && requests.Pending().All(p => p.Service != service.Id) && reported.TryAdd(service.Id, version))
            {
                var list = changes.ForDeploy(service, state.Active, version);
                await notifier.BroadcastAsync(t => Cards.ArtifactArrived(t, state, version, list), cancellationToken);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The check of the services failed")]
    private partial void LogFailed(Exception exception);
}
