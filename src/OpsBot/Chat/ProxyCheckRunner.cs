using OpsBot.Networking;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types.Enums;

namespace OpsBot.Chat;

/// <summary>
/// The check of the proxies by an administrator (/proxy). The check can take up to a minute,
/// thus it runs in the background and does not stop the processing of other updates.
/// </summary>
internal interface IProxyCheck
{
    bool IsRunning { get; }

    /// <summary>
    /// Starts the check. At the end, the bot replaces the text of the message <paramref name="messageId"/> with the result
    /// in the language <paramref name="language"/>. Returns false if a check runs now.
    /// </summary>
    bool TryStart(long chatId, int messageId, Language language);
}

/// <summary>
/// Runs <see cref="ProxyChecker"/> in the background: one check at a time. At the end, it replaces the text of the message
/// with the result.
/// </summary>
internal sealed partial class ProxyCheckRunner(ITelegramBotClient bot, ProxyChecker checker, ILogger<ProxyCheckRunner> logger) : IProxyCheck
{
    /// <summary>The limit of all the check: each step has its own timeout, this is protection only.</summary>
    private static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(3);

    private int running;

    public bool IsRunning => Volatile.Read(ref running) == 1;

    public bool TryStart(long chatId, int messageId, Language language)
    {
        if (Interlocked.CompareExchange(ref running, 1, 0) != 0)
        {
            return false;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await RunAsync(chatId, messageId, language);
            }
            finally
            {
                Volatile.Write(ref running, 0);
            }
        });
        return true;
    }

    /// <summary>One check and the result in the message (internal for the tests).</summary>
    internal async Task RunAsync(long chatId, int messageId, Language language)
    {
        using var cts = new CancellationTokenSource(MaxDuration);
        var t = Texts.For(language);
        Card card;
        try
        {
            card = Cards.ProxyReport(t, await checker.CheckAsync(cts.Token));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogCheckFailed(e);
            card = new Card(t.ProxyCheckFailed(Html.Escape(Failure.FromException(e).For(t))), Cards.ProxyKeyboard(t));
        }

        try
        {
            await bot.EditMessageText(chatId, messageId, card.Text, ParseMode.Html, replyMarkup: card.Keyboard,
                linkPreviewOptions: Notifier.NoPreview, cancellationToken: CancellationToken.None);
        }
        catch (ApiRequestException e)
        {
            LogSendFailed(chatId, e.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The check of the proxies failed")]
    private partial void LogCheckFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot show the result of the proxy check to the administrator {ChatId}: {Error}")]
    private partial void LogSendFailed(long chatId, string error);
}
