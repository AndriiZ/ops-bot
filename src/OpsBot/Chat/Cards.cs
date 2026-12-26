using System.Text;
using OpsBot.Networking;
using OpsBot.Services;
using Telegram.Bot.Types.ReplyMarkups;

namespace OpsBot.Chat;

/// <summary>A message of the bot: HTML text and optional buttons.</summary>
internal sealed record Card(string Text, InlineKeyboardMarkup? Keyboard = null);

/// <summary>
/// The messages of the bot. The callback data: "o" overview, "s:id" service, "d:id:v" and "D:id:v" deploy (ask, confirm),
/// "r:id:v" and "R:id:v" rollback, "j:id" journal, "lang" other language, "px:run" the proxy check again, "st" the statistics again,
/// "cmd:name" a command of the button «Інші команди». Telegram accepts up to 64 bytes.
/// </summary>
internal static class Cards
{
    private const int MaxChanges = 15;

    public static Card Overview(Texts t, IReadOnlyList<ServiceState> states, string servicesFile)
    {
        if (states.Count == 0)
        {
            return new Card(t.NoServices(Html.Escape(servicesFile)), new InlineKeyboardMarkup([[Button(t.Refresh, "o"), Button(t.OtherLanguage, "lang")]]));
        }

        var text = new StringBuilder($"<b>{t.Services}</b>\n");
        foreach (var state in states)
        {
            text.Append('\n').Append(state.Ok ? "🟢 " : "🔴 ").Append($"<b>{Html.Escape(state.Service.Title)}</b> · ")
                .Append(state.Active ?? t.NoRelease);
            if (state.NewArtifact is { } artifact)
            {
                text.Append(" · ").Append(t.NewArtifactShort(artifact));
            }
        }

        var rows = states.Select(s => new[] { Button(t.ServiceButton(s.Service.Title), "s:" + s.Service.Id) }).ToList();
        rows.Add([Button(t.Refresh, "o"), Button(t.OtherLanguage, "lang")]);
        return new Card(text.ToString(), new InlineKeyboardMarkup(rows));
    }

    public static Card Service(Texts t, ServiceState state, PendingRequest? pending, TimeZoneInfo zone)
    {
        var service = state.Service;
        var text = new StringBuilder()
            .Append(state.Ok ? "🟢 " : "🔴 ").Append($"<b>{Html.Escape(service.Title)}</b> · <code>{service.Id}</code>\n")
            .Append(t.Unit(state.Unit, zone)).Append('\n')
            .Append(t.Health(state.Health)).Append('\n')
            .Append(t.ActiveVersion(state.Active));
        var previous = state.Releases.Where(r => ReleaseVersion.Compare(r, state.Active) < 0).ToList();
        if (previous.Count > 0)
        {
            text.Append('\n').Append(t.PreviousReleases(previous));
        }

        if (state.NewArtifact is { } artifact)
        {
            text.Append('\n').Append(t.NewArtifact(artifact));
        }

        if (pending is not null)
        {
            text.Append("\n\n").Append(t.Waiting(pending));
        }

        var rows = new List<InlineKeyboardButton[]>();
        if (pending is null && state.NewArtifact is { } candidate)
        {
            rows.Add([Button(t.DeployButton(candidate), $"d:{service.Id}:{candidate}")]);
        }

        if (pending is null && service.GithubRepo is not null)
        {
            rows.Add([Button(t.UpdateButton(PendingRequest.Latest), $"u:{service.Id}:{PendingRequest.Latest}")]);
        }

        if (pending is null && state.Previous is { } target)
        {
            rows.Add([Button(t.RollbackButton(target), $"r:{service.Id}:{target}")]);
        }

        rows.Add([Button(t.JournalButton, "j:" + service.Id), Button(t.Refresh, "s:" + service.Id)]);
        rows.Add([Button(t.AllServices, "o")]);
        return new Card(text.ToString(), new InlineKeyboardMarkup(rows));
    }

    public static Card AskDeploy(Texts t, ServiceState state, string version, IReadOnlyList<Change>? changes)
    {
        var text = new StringBuilder(t.AskDeploy(Html.Escape(state.Service.Title), version, state.Active));
        AppendChanges(text, t, t.ChangesToDeploy, changes);
        return new Card(text.ToString(), new InlineKeyboardMarkup(
        [
            [Button(t.ConfirmDeploy, $"D:{state.Service.Id}:{version}")],
            [Button(t.Cancel, "s:" + state.Service.Id)],
        ]));
    }

    public static Card AskUpdate(Texts t, ServiceState state, string version) =>
        new(t.AskUpdate(Html.Escape(state.Service.Title), version, state.Active, Html.Escape(state.Service.GithubRepo ?? "")), new InlineKeyboardMarkup(
        [
            [Button(t.ConfirmUpdate, $"U:{state.Service.Id}:{version}")],
            [Button(t.Cancel, "s:" + state.Service.Id)],
        ]));

    public static Card AskRollback(Texts t, ServiceState state, string version, IReadOnlyList<Change>? changes)
    {
        var text = new StringBuilder(t.AskRollback(Html.Escape(state.Service.Title), version, state.Active!));
        AppendChanges(text, t, t.ChangesToRemove, changes);
        return new Card(text.ToString(), new InlineKeyboardMarkup(
        [
            [Button(t.ConfirmRollback, $"R:{state.Service.Id}:{version}")],
            [Button(t.Cancel, "s:" + state.Service.Id)],
        ]));
    }

    public static Card Queued(Texts t, PendingRequest request, string title) =>
        new(t.Queued(request, Html.Escape(title)), new InlineKeyboardMarkup([[Button(t.ServiceButton(title), "s:" + request.Service)]]));

    /// <summary>The result of ops-runner: what happened, the cause of a failure, the changes, the journal.</summary>
    public static Card Result(Texts t, PendingRequest request, string title, int exitCode, DeployLog log)
    {
        if (request.Action == DeployAction.Update && exitCode == 1 && log.Code == "active")
        {
            return new Card(t.AlreadyLatest(Html.Escape(title), request.Version),
                new InlineKeyboardMarkup([[Button(t.ServiceButton(title), "s:" + request.Service)]]));
        }

        var text = new StringBuilder(t.Headline(request, Html.Escape(title), exitCode));
        var done = exitCode == 0;
        if (!done)
        {
            text.Append("\n\n").Append(t.ReasonLine(t.Reason(log.Code), log.Detail));
        }

        // An update that did not download the release has no list of changes.
        if (request.Action != DeployAction.Update || request.Changes is not null)
        {
            var heading = request.Action is DeployAction.Deploy or DeployAction.Update
                ? (done ? t.ChangesDeployed : t.ChangesNotDeployed)
                : (done ? t.ChangesRemoved : t.ChangesNotRemoved);
            AppendChanges(text, t, heading, request.Changes);
        }

        if (!done && log.Journal.Length > 0)
        {
            text.Append("\n\n").Append(t.ServiceJournal).Append($"\n<pre>{Html.Escape(Html.Tail(log.Journal, 1500))}</pre>");
        }
        else if (!done && log.Output.Length > 0)
        {
            text.Append("\n\n").Append(t.DeployOutput).Append($"\n<pre>{Html.Escape(Html.Tail(log.Output, 1200))}</pre>");
        }

        return new Card(text.ToString(), new InlineKeyboardMarkup([[Button(t.ServiceButton(title), "s:" + request.Service)]]));
    }

    public static Card ArtifactArrived(Texts t, ServiceState state, string version, IReadOnlyList<Change>? changes)
    {
        var text = new StringBuilder(t.ArtifactArrived(Html.Escape(state.Service.Title), version, state.Active));
        AppendChanges(text, t, t.ChangesToDeploy, changes);
        return new Card(text.ToString(), new InlineKeyboardMarkup(
        [
            [Button(t.DeployButton(version), $"d:{state.Service.Id}:{version}")],
            [Button(t.ServiceButton(state.Service.Title), "s:" + state.Service.Id)],
        ]));
    }

    public static Card Journal(Texts t, ServiceDefinition service, string? journal) =>
        new(t.JournalTitle(Html.Escape(service.Title)) + "\n" + (journal is null
            ? t.NoJournal
            : $"<pre>{Html.Escape(Html.Tail(journal.Trim(), 3500))}</pre>"));

    /// <summary>The statistics of the host. The button "st" shows the new numbers in the same message.</summary>
    public static Card Stats(Texts t, TimeSpan server, TimeSpan bot, string version, IReadOnlyList<DiskUsage> disks)
    {
        var text = new StringBuilder(t.StatsTitle).Append("\n\n")
            .Append(t.ServerUptime(t.Duration(server))).Append('\n')
            .Append(t.BotUptime(t.Duration(bot), Html.Escape(version)));
        if (disks.Count == 0)
        {
            text.Append('\n').Append(t.NoDisks);
        }

        foreach (var disk in disks)
        {
            text.Append('\n').Append(t.DiskFree(Html.Escape(disk.Path), disk.Free, disk.Total));
        }

        return new Card(text.ToString(), new InlineKeyboardMarkup([[Button(t.Refresh, "st")]]));
    }

    /// <summary>The button of the proxy check: "px:run" starts the check again in the same message.</summary>
    public static InlineKeyboardMarkup ProxyKeyboard(Texts t) => new(Button(t.RunAgain, "px:run"));

    /// <summary>The result of the check of the proxies. The first proxy is the main proxy, the others are reserve proxies.</summary>
    public static Card ProxyReport(Texts t, IReadOnlyList<ProxyCheckResult> results)
    {
        if (results.Count == 0)
        {
            return new Card(t.NoProxies, ProxyKeyboard(t));
        }

        var text = new StringBuilder(t.ProxyTitle).Append('\n');
        for (var i = 0; i < results.Count; i++)
        {
            var result = results[i];
            var connected = result.Steps.FirstOrDefault(s => s.Step == ProxyCheckStep.Connect)?.Failure is null;
            var icon = result.Works ? "✅" : connected ? "⚠️" : "❌";
            text.Append($"\n{icon} <b>{i + 1}.</b> <code>{Html.Escape(result.Address)}</code> ({t.ProxyRole(i == 0)})\n");
            foreach (var step in result.Steps)
            {
                text.Append(step.Failure is { } failure
                    ? $"    ❌ {t.ProxyStep(step.Step)}: {Html.Escape(failure.For(t))}\n"
                    : $"    ✅ {t.ProxyStep(step.Step)}\n");
            }

            if (!connected)
            {
                text.Append("    ⏭ ").Append(t.ProxySkipped).Append('\n');
            }
        }

        var working = results.Select((r, i) => (r, i)).FirstOrDefault(x => x.r.Works);
        text.Append('\n').Append(working.r is null
            ? "❌ " + t.ProxyNoneWorks
            : working.i == 0
                ? t.ProxyMainWorks
                : t.ProxyReserveWorks(Html.Escape(working.r.Address)));
        return new Card(text.ToString(), ProxyKeyboard(t));
    }

    /// <summary>
    /// A new release on GitHub (from the webhook): the changes after the previous release.
    /// <paramref name="updateService"/> is the id of the service whose GITHUB_REPO is this repository: the button "U:id:version"
    /// asks ops-runner to download and deploy the release. Null: no such service, or the release is not newer.
    /// </summary>
    public static Card ReleaseAnnounced(Texts t, string repository, string tag, string? commit, ReleaseNotes? notes, string? updateService = null)
    {
        var text = new StringBuilder(t.ReleaseAnnounced(repository, tag, commit)).Append('\n')
            .Append(updateService is null ? t.ReleaseHint : t.ReleaseUpdateHint);
        if (notes is not null && notes.Changes.Count > 0)
        {
            AppendChanges(text, t, t.ChangesSince(notes.Since), notes.Changes);
            if (notes.Omitted > 0)
            {
                text.Append('\n').Append(t.More(notes.Omitted));
            }
        }

        var version = tag[1..];
        return new Card(text.ToString(), updateService is null
            ? null
            : new InlineKeyboardMarkup([[Button(t.UpdateButton(version), $"U:{updateService}:{version}")]]));
    }

    /// <summary>"Heading (N):" and the newest changes. Null: the release has no CHANGES.json.</summary>
    internal static void AppendChanges(StringBuilder text, Texts t, string heading, IReadOnlyList<Change>? changes)
    {
        text.Append("\n\n");
        if (changes is null)
        {
            text.Append(t.NoChangeList);
            return;
        }

        if (changes.Count == 0)
        {
            text.Append(t.NoChanges);
            return;
        }

        text.Append($"<b>{heading}</b> ({changes.Count}):");
        foreach (var change in changes.Take(MaxChanges))
        {
            text.Append("\n• ").Append(Html.Escape(Html.Cut(t.ChangeText(change), 200)));
        }

        if (changes.Count > MaxChanges)
        {
            text.Append('\n').Append(t.More(changes.Count - MaxChanges));
        }
    }

    private static InlineKeyboardButton Button(string text, string data) => InlineKeyboardButton.WithCallbackData(text, data);
}
