using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using OpsBot.Chat;
using Telegram.Bot;

namespace OpsBot.Tests;

/// <summary>The start and stop messages to the administrators, and the message about a run without a correct stop.</summary>
public sealed class LifecycleNotifierTests : IDisposable
{
    private const long Admin = 1;

    private readonly HostLayout host = new();
    private readonly FakeBotApi telegram = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 5, 9, 0, 0, TimeSpan.Zero));

    public void Dispose() => host.Dispose();

    /// <summary>The time of the crash in the zone of the bot. The zone may be UTC where the system has no Europe/Kyiv.</summary>
    private static string CrashTime { get; } =
        Texts.Date(new DateTimeOffset(2026, 11, 5, 5, 0, 0, TimeSpan.Zero), BotHandler.FindZone("Europe/Kyiv"));

    private string MarkFile => Path.Combine(host.State, "lifecycle");

    [Fact]
    public async Task Start_and_stop_send_messages_and_keep_the_mark()
    {
        var ct = TestContext.Current.CancellationToken;
        var notifier = Create();

        await notifier.StartedAsync(ct);
        var start = Assert.Single(telegram.SentTo(Admin)).Text;
        Assert.Equal($"🟢 Бот запущено. Версія {AppVersion.Current}.", start);
        Assert.StartsWith($"running|{AppVersion.Current}|", File.ReadAllText(MarkFile), StringComparison.Ordinal);

        time.Advance(new TimeSpan(2, 5, 0));
        await notifier.StoppingAsync(ct);
        Assert.Equal($"🔴 Бот зупиняється (версія {AppVersion.Current}, працював 2 год 5 хв).", telegram.SentTo(Admin).Last().Text);
        Assert.StartsWith($"stopped|{AppVersion.Current}|", File.ReadAllText(MarkFile), StringComparison.Ordinal);

        // A second stop of the host sends nothing.
        await notifier.StoppingAsync(ct);
        Assert.Equal(2, telegram.SentTo(Admin).Count);

        // A start after a correct stop: no warning about a crash.
        var next = Create();
        await next.StartedAsync(ct);
        Assert.Equal($"🟢 Бот запущено. Версія {AppVersion.Current}.", telegram.SentTo(Admin).Last().Text);
    }

    [Fact]
    public async Task A_crash_is_reported_once_and_a_crash_loop_is_quiet()
    {
        var ct = TestContext.Current.CancellationToken;
        File.WriteAllText(MarkFile, "running|1.0.0.1|2026-11-05T05:00:00.0000000Z");

        await Create().StartedAsync(ct);
        var start = Assert.Single(telegram.SentTo(Admin)).Text;
        Assert.StartsWith("🟢 Бот запущено", start, StringComparison.Ordinal);
        Assert.Contains("Попередня версія: 1.0.0.1", start, StringComparison.Ordinal);
        Assert.Contains($"Попередній запуск (1.0.0.1 з {CrashTime}) завершився без штатної зупинки", start, StringComparison.Ordinal);
        Assert.Contains("journalctl -u ops-bot", start, StringComparison.Ordinal);

        // A crash again soon after the message (a crash loop): the next start does not send a message again.
        time.Advance(TimeSpan.FromMinutes(1));
        File.WriteAllText(MarkFile, "running|1.0.0.1|2026-11-05T05:00:00.0000000Z");
        await Create().StartedAsync(ct);
        Assert.Single(telegram.SentTo(Admin));

        // After the quiet period, the message comes again.
        time.Advance(TimeSpan.FromMinutes(15));
        File.WriteAllText(MarkFile, "running|1.0.0.1|2026-11-05T05:00:00.0000000Z");
        await Create().StartedAsync(ct);
        Assert.Equal(2, telegram.SentTo(Admin).Count);
    }

    [Fact]
    public async Task The_message_comes_in_the_language_of_the_administrator()
    {
        var ct = TestContext.Current.CancellationToken;
        new AdminLanguages(Options.Create(new OpsOptions { StateDirectory = host.State })).Set(Admin, Language.En);
        File.WriteAllText(MarkFile, "running|1.0.0.1|2026-11-05T05:00:00.0000000Z");
        var notifier = Create();

        await notifier.StartedAsync(ct);
        var start = Assert.Single(telegram.SentTo(Admin)).Text;
        Assert.StartsWith("🟢 The bot started.", start, StringComparison.Ordinal);
        Assert.Contains("Previous version: 1.0.0.1", start, StringComparison.Ordinal);
        Assert.Contains($"The previous run (1.0.0.1 since {CrashTime}) did not stop correctly", start, StringComparison.Ordinal);

        time.Advance(TimeSpan.FromMinutes(45));
        await notifier.StoppingAsync(ct);
        Assert.Contains("ran for 45 min", telegram.SentTo(Admin).Last().Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Switched_off_it_sends_nothing_and_writes_no_mark()
    {
        var ct = TestContext.Current.CancellationToken;
        var notifier = Create(notify: false);

        await notifier.StartedAsync(ct);
        await notifier.StoppingAsync(ct);

        Assert.Empty(telegram.SentTo(Admin));
        Assert.False(File.Exists(MarkFile));
    }

    [Fact]
    public async Task A_failure_of_Telegram_does_not_stop_the_start()
    {
        var ct = TestContext.Current.CancellationToken;
        var notifier = Create(handler: new ThrowingHandler());

        await notifier.StartedAsync(ct);
        await notifier.StoppingAsync(ct);

        Assert.StartsWith("stopped|", File.ReadAllText(MarkFile), StringComparison.Ordinal);
    }

    private LifecycleNotifier Create(bool notify = true, HttpMessageHandler? handler = null)
    {
        var bot = new TelegramBotClient("123456:TEST", new HttpClient(handler ?? telegram));
        var botOptions = Options.Create(new BotOptions { AdminIds = [Admin], NotifyLifecycle = notify });
        var opsOptions = Options.Create(new OpsOptions { StateDirectory = host.State, TimeZone = "Europe/Kyiv" });
        var notifier = new Notifier(bot, botOptions, new AdminLanguages(opsOptions), NullLogger<Notifier>.Instance);
        return new LifecycleNotifier(notifier, time, botOptions, opsOptions, NullLogger<LifecycleNotifier>.Instance);
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Connection refused");
    }
}
