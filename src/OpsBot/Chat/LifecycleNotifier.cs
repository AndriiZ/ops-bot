using System.Globalization;
using Microsoft.Extensions.Options;

namespace OpsBot.Chat;

/// <summary>
/// Sends a message to the administrators when the bot starts and when it stops.
/// A file in the state directory keeps a «running» mark. If the mark stays after the previous run, that run did not stop correctly
/// (a crash, a kill by systemd, a power loss): the start message tells about it.
/// </summary>
internal sealed partial class LifecycleNotifier(
    Notifier notifier,
    TimeProvider time,
    IOptions<BotOptions> botOptions,
    IOptions<OpsOptions> opsOptions,
    ILogger<LifecycleNotifier> logger) : IHostedLifecycleService
{
    private const string Running = "running";
    private const string Stopped = "stopped";

    /// <summary>The stop message must not delay the stop of the service for a long time.</summary>
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    /// <summary>systemd restarts the bot after a crash in 5 s. In a crash loop, send the start message once in this period.</summary>
    private static readonly TimeSpan CrashLoopQuietPeriod = TimeSpan.FromMinutes(15);

    private DateTime startedAt;
    private int stopping;

    private string MarkFile => Path.Combine(opsOptions.Value.StateDirectory, "lifecycle");

    private string NotifiedFile => Path.Combine(opsOptions.Value.StateDirectory, "lifecycle-notified-at");

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StartedAsync(CancellationToken cancellationToken)
    {
        if (!botOptions.Value.NotifyLifecycle)
        {
            return;
        }

        startedAt = time.GetUtcNow().UtcDateTime;
        var previous = ReplaceMark($"{Running}|{AppVersion.Current}|{startedAt:O}");
        var crashed = previous is [Running, _, _];
        if (!AllowStartMessage(crashed))
        {
            LogCrashLoop();
            return;
        }

        var version = Html.Escape(AppVersion.Current);
        string? oldVersion = previous is [_, var v, _] && v != AppVersion.Current ? Html.Escape(v) : null;
        var zone = BotHandler.FindZone(opsOptions.Value.TimeZone);
        DateTimeOffset? crashedSince = null;
        string? crashedVersion = null;
        if (crashed && previous is [_, var crashVersion, var crashAt])
        {
            crashedVersion = Html.Escape(crashVersion);
            if (DateTime.TryParse(crashAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var started))
            {
                crashedSince = new DateTimeOffset(started.ToUniversalTime(), TimeSpan.Zero);
            }
        }

        await SendAsync(
            t => new Card(
                t.BotStarted(version)
                + (oldVersion is null ? "" : t.PreviousVersion(oldVersion))
                + (crashedVersion is null ? "" : t.PreviousRunCrashed(crashedVersion, crashedSince is { } since ? Texts.Date(since, zone) : null))),
            cancellationToken);
    }

    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        // The host can stop two times (for example, WebApplicationFactory and then Program.Main).
        // A second stop must not write the mark again.
        if (!botOptions.Value.NotifyLifecycle || Interlocked.Exchange(ref stopping, 1) == 1)
        {
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(StopTimeout);
        var now = time.GetUtcNow().UtcDateTime;
        ReplaceMark($"{Stopped}|{AppVersion.Current}|{now:O}");
        var version = Html.Escape(AppVersion.Current);
        TimeSpan? uptime = startedAt == default ? null : now - startedAt;
        await SendAsync(t => new Card(t.BotStopping(version, uptime is { } up ? t.Duration(up) : null)), timeout.Token);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// After a crash, the start message comes not more frequently than <see cref="CrashLoopQuietPeriod"/>.
    /// A start after a correct stop always gets the message.
    /// </summary>
    private bool AllowStartMessage(bool crashed)
    {
        try
        {
            var now = time.GetUtcNow().UtcDateTime;
            if (crashed && File.Exists(NotifiedFile)
                && DateTime.TryParse(File.ReadAllText(NotifiedFile), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var notifiedAt)
                && now - notifiedAt < CrashLoopQuietPeriod)
            {
                return false;
            }

            Directory.CreateDirectory(opsOptions.Value.StateDirectory);
            File.WriteAllText(NotifiedFile, now.ToString("O", CultureInfo.InvariantCulture));
            return true;
        }
        catch (IOException e)
        {
            LogMarkFailed(e);
            return true;
        }
    }

    /// <summary>Writes the new mark. Returns the parts of the previous mark (state, version, time) or null.</summary>
    private string[]? ReplaceMark(string value)
    {
        try
        {
            var previous = File.Exists(MarkFile) ? File.ReadAllText(MarkFile).Trim().Split('|') : null;
            Directory.CreateDirectory(opsOptions.Value.StateDirectory);
            File.WriteAllText(MarkFile, value);
            return previous;
        }
        catch (IOException e)
        {
            LogMarkFailed(e);
            return null;
        }
    }

    /// <summary>
    /// A message to the administrators, each in the own language. A failure of Telegram (or a time limit at the stop)
    /// must not stop the start or the stop of the bot.
    /// </summary>
    private async Task SendAsync(Func<Texts, Card> message, CancellationToken cancellationToken)
    {
        try
        {
            await notifier.BroadcastAsync(message, cancellationToken);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            LogSendFailed(e.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A start after a crash: the message to the administrators is skipped (sent recently)")]
    private partial void LogCrashLoop();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot write the state of the start to the state directory")]
    private partial void LogMarkFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot send the message about the start or the stop: {Error}")]
    private partial void LogSendFailed(string error);
}
