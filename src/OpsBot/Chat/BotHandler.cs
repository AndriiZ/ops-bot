using Microsoft.Extensions.Options;
using OpsBot.Services;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace OpsBot.Chat;

/// <summary>The commands and the buttons of the administrators. Other users get no access.</summary>
internal sealed class BotHandler(
    ITelegramBotClient bot,
    IOptions<BotOptions> botOptions,
    IOptions<OpsOptions> opsOptions,
    ServiceCatalog catalog,
    ServiceInspector inspector,
    ChangeReader changes,
    DeployRequests requests,
    AdminLanguages languages,
    MenuVersions menus,
    IProxyCheck proxies,
    IHostStats stats)
{
    private readonly TimeZoneInfo zone = FindZone(opsOptions.Value.TimeZone);

    public Task HandleAsync(Update update, CancellationToken cancellationToken) => update switch
    {
        { Message: { } message } => OnMessageAsync(message, cancellationToken),
        { CallbackQuery: { } query } => OnCallbackAsync(query, cancellationToken),
        _ => Task.CompletedTask,
    };

    private bool IsAdmin(long userId) => botOptions.Value.AdminIds.Contains(userId);

    private async Task OnMessageAsync(Message message, CancellationToken cancellationToken)
    {
        if (message.Chat.Type != ChatType.Private || message.From is not { } user || message.Text is not { } text)
        {
            return;
        }

        var command = text.Split(' ', 2)[0].Split('@')[0];
        if (!IsAdmin(user.Id))
        {
            // The ID helps the owner to add an administrator to Bot:AdminIds.
            if (command == "/start")
            {
                await SendAsync(message.Chat.Id, new Card(Texts.NoAccess(user.Id)), cancellationToken);
            }

            return;
        }

        var t = Texts.For(languages.Get(user.Id, user.LanguageCode));
        // A button of the command menu is a command, not a text: its text has no "/".
        var name = CommandMenu.TryGetCommand(text, out var menuCommand)
            ? menuCommand
            : command switch { "/start" => "start", "/status" => "status", "/stats" => "stats", "/proxy" => "proxy", _ => "help" };
        await RunCommandAsync(name, message.Chat.Id, user.Id, t, cancellationToken);

        // The buttons changed after the administrator got them (or the administrator never got them): the bot sends them once.
        if (name is not ("start" or "lang") && menus.Get(user.Id) < CommandMenu.Version)
        {
            await SendMenuAsync(message.Chat.Id, user.Id, t, cancellationToken);
        }
    }

    /// <summary>The command of the slash, of a menu button or of a button «Інші команди».</summary>
    private async Task RunCommandAsync(string name, long chatId, long userId, Texts t, CancellationToken cancellationToken)
    {
        switch (name)
        {
            case "start":
                await SendMenuAsync(chatId, userId, t, cancellationToken);
                await SendAsync(chatId, await OverviewAsync(t, cancellationToken), cancellationToken);
                break;
            case "status":
                await SendAsync(chatId, await OverviewAsync(t, cancellationToken), cancellationToken);
                break;
            case "stats":
                await SendAsync(chatId, StatsCard(t), cancellationToken);
                break;
            case "proxy":
                await StartProxyCheckAsync(chatId, t, cancellationToken);
                break;
            case CommandMenu.MoreCommand:
                await SendAsync(chatId, new Card(t.MoreTitle, CommandMenu.MoreKeyboard(t)), cancellationToken);
                break;
            case "lang":
                t = Texts.For(t.Language == Language.Uk ? Language.En : Language.Uk);
                languages.Set(userId, t.Language);
                // The labels of the buttons change with the language.
                await SendMenuAsync(chatId, userId, t, cancellationToken);
                await SendAsync(chatId, await OverviewAsync(t, cancellationToken), cancellationToken);
                break;
            default:
                await SendAsync(chatId, new Card(t.Help), cancellationToken);
                break;
        }
    }

    /// <summary>The uptime of the server and of the bot, the free space of the disks.</summary>
    private Card StatsCard(Texts t) => Cards.Stats(t, stats.ServerUptime(), stats.BotUptime(), AppVersion.Current, stats.Disks());

    /// <summary>The command buttons under the input field.</summary>
    private async Task SendMenuAsync(long chatId, long userId, Texts t, CancellationToken cancellationToken)
    {
        await bot.SendMessage(chatId, t.MenuShown, ParseMode.Html, replyMarkup: CommandMenu.Keyboard(t), linkPreviewOptions: Notifier.NoPreview,
            cancellationToken: cancellationToken);
        menus.Set(userId, CommandMenu.Version);
    }

    /// <summary>/proxy: the check can take up to a minute: it runs in the background and replaces this message with the result.</summary>
    private async Task StartProxyCheckAsync(long chatId, Texts t, CancellationToken cancellationToken)
    {
        var sent = await bot.SendMessage(chatId, t.ProxyChecking, ParseMode.Html, linkPreviewOptions: Notifier.NoPreview,
            cancellationToken: cancellationToken);
        if (!proxies.TryStart(chatId, sent.MessageId, t.Language))
        {
            await bot.EditMessageText(chatId, sent.MessageId, t.ProxyCheckRunning, ParseMode.Html, linkPreviewOptions: Notifier.NoPreview,
                cancellationToken: cancellationToken);
        }
    }

    /// <summary>The button "px:run": the check again in the same message. Returns the text for the answer to the button.</summary>
    private async Task<string?> RestartProxyCheckAsync(Texts t, Message message, CancellationToken cancellationToken)
    {
        if (proxies.IsRunning)
        {
            return t.ProxyCheckRunning;
        }

        // The text "checking" goes first: the check can end quickly and replace it with the result.
        await EditAsync(message, new Card(t.ProxyChecking), cancellationToken);
        if (!proxies.TryStart(message.Chat.Id, message.MessageId, t.Language))
        {
            await EditAsync(message, new Card(t.ProxyCheckRunning, Cards.ProxyKeyboard(t)), cancellationToken);
        }

        return null;
    }

    private async Task OnCallbackAsync(CallbackQuery query, CancellationToken cancellationToken)
    {
        if (!IsAdmin(query.From.Id) || query.Message is not { } message || query.Data is not { } data)
        {
            await bot.AnswerCallbackQuery(query.Id, Texts.Uk.NoAccessShort, cancellationToken: cancellationToken);
            return;
        }

        var t = Texts.For(languages.Get(query.From.Id, query.From.LanguageCode));
        string? notice = null;
        switch (data.Split(':'))
        {
            case ["o"]:
                await EditAsync(message, await OverviewAsync(t, cancellationToken), cancellationToken);
                break;
            case ["lang"]:
                t = Texts.For(t.Language == Language.Uk ? Language.En : Language.Uk);
                languages.Set(query.From.Id, t.Language);
                await EditAsync(message, await OverviewAsync(t, cancellationToken), cancellationToken);
                // The labels of the command buttons change with the language.
                await SendMenuAsync(message.Chat.Id, query.From.Id, t, cancellationToken);
                break;
            case ["st"]:
                await EditAsync(message, StatsCard(t), cancellationToken);
                break;
            case ["px", "run"]:
                notice = await RestartProxyCheckAsync(t, message, cancellationToken);
                break;
            case ["u" or "U", var id, var version]:
                notice = await UpdateAsync(t, message, query.From.Id, data[0], id, version, cancellationToken);
                break;
            case ["f", _, _]:
                // The button "Download the release" of a message from an older version of the bot.
                notice = t.Outdated;
                break;
            case ["cmd", var menuCommand] when CommandMenu.IsMoreCommand(menuCommand):
                await RunCommandAsync(menuCommand, message.Chat.Id, query.From.Id, t, cancellationToken);
                break;
            case ["s", var id]:
                notice = await ShowServiceAsync(t, message, id, cancellationToken);
                break;
            case ["j", var id]:
                if (catalog.Find(id) is { } service)
                {
                    await SendAsync(message.Chat.Id, Cards.Journal(t, service, await inspector.JournalAsync(service, cancellationToken)), cancellationToken);
                }

                break;
            case ["d" or "D" or "r" or "R", var id, var version]:
                notice = await DeployOrRollbackAsync(t, message, query.From.Id, data[0], id, version, cancellationToken);
                break;
        }

        await bot.AnswerCallbackQuery(query.Id, notice, cancellationToken: cancellationToken);
    }

    private async Task<string?> ShowServiceAsync(Texts t, Message message, string id, CancellationToken cancellationToken)
    {
        if (catalog.Find(id) is not { } service)
        {
            return t.UnknownService;
        }

        var state = await inspector.InspectAsync(service, cancellationToken);
        await EditAsync(message, Cards.Service(t, state, Pending(id), zone), cancellationToken);
        return null;
    }

    /// <summary>
    /// The update from GitHub: ops-runner downloads the release and deploys it (the smoke test and the rollback are in deploy.sh).
    /// "u" asks. "U" writes the request: the announcement of a release has this button, because it already shows the changes.
    /// </summary>
    private async Task<string?> UpdateAsync(
        Texts t, Message message, long userId, char step, string id, string version, CancellationToken cancellationToken)
    {
        // Only a service with GITHUB_REPO in service.env: ops-runner takes the repository from there, not from the request.
        if (catalog.Find(id) is not { GithubRepo: not null } service || (version != PendingRequest.Latest && !ReleaseVersion.IsValid(version)))
        {
            return t.UnknownService;
        }

        if (Pending(id) is not null)
        {
            return t.Busy;
        }

        var state = await inspector.InspectAsync(service, cancellationToken);
        if (version != PendingRequest.Latest && !ReleaseVersion.IsNewer(version, state.Active))
        {
            return t.Outdated;
        }

        if (step == 'u')
        {
            await EditAsync(message, Cards.AskUpdate(t, state, version), cancellationToken);
            return null;
        }

        if (requests.Create(DeployAction.Update, id, version, state.Active, null, userId) is not { } request)
        {
            return t.Busy;
        }

        await EditAsync(message, Cards.Queued(t, request, service.Title), cancellationToken);
        return null;
    }

    /// <summary>"d"/"r" ask with the list of changes; "D"/"R" write the request for ops-runner.</summary>
    private async Task<string?> DeployOrRollbackAsync(
        Texts t, Message message, long userId, char step, string id, string version, CancellationToken cancellationToken)
    {
        if (catalog.Find(id) is not { } service)
        {
            return t.UnknownService;
        }

        if (Pending(id) is not null)
        {
            return t.Busy;
        }

        var state = await inspector.InspectAsync(service, cancellationToken);
        var deploy = step is 'd' or 'D';
        // The state can change after the card: the version must still be a correct target.
        var valid = ReleaseVersion.IsValid(version) && (deploy
            ? state.Artifacts.Contains(version) && ReleaseVersion.IsNewer(version, state.Active)
            : state.Active is not null && version != state.Active && state.Releases.Contains(version));
        if (!valid)
        {
            await EditAsync(message, Cards.Service(t, state, null, zone), cancellationToken);
            return t.Outdated;
        }

        var list = deploy
            ? changes.ForDeploy(service, state.Active, version)
            : changes.ForRollback(service, state.Active!, version);
        if (step is 'd' or 'r')
        {
            await EditAsync(message, deploy ? Cards.AskDeploy(t, state, version, list) : Cards.AskRollback(t, state, version, list), cancellationToken);
            return null;
        }

        var action = deploy ? DeployAction.Deploy : DeployAction.Rollback;
        if (requests.Create(action, id, version, state.Active, list, userId) is not { } request)
        {
            return t.Busy;
        }

        await EditAsync(message, Cards.Queued(t, request, service.Title), cancellationToken);
        return null;
    }

    private async Task<Card> OverviewAsync(Texts t, CancellationToken cancellationToken)
    {
        var states = new List<ServiceState>();
        foreach (var service in catalog.All())
        {
            states.Add(await inspector.InspectAsync(service, cancellationToken));
        }

        return Cards.Overview(t, states, opsOptions.Value.ServicesFile);
    }

    private PendingRequest? Pending(string id) => requests.Pending().FirstOrDefault(p => p.Service == id);

    private Task SendAsync(long chatId, Card card, CancellationToken cancellationToken) =>
        bot.SendMessage(chatId, card.Text, ParseMode.Html, replyMarkup: card.Keyboard, linkPreviewOptions: Notifier.NoPreview,
            cancellationToken: cancellationToken);

    private async Task EditAsync(Message message, Card card, CancellationToken cancellationToken)
    {
        try
        {
            await bot.EditMessageText(message.Chat.Id, message.MessageId, card.Text, ParseMode.Html, replyMarkup: card.Keyboard,
                linkPreviewOptions: Notifier.NoPreview, cancellationToken: cancellationToken);
        }
        catch (ApiRequestException e) when (e.Message.Contains("message is not modified", StringComparison.OrdinalIgnoreCase))
        {
            // The card did not change after "Refresh".
        }
    }

    internal static TimeZoneInfo FindZone(string id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
    }
}
