using System.Globalization;
using OpsBot.Networking;
using OpsBot.Services;

namespace OpsBot.Chat;

public enum Language
{
    Uk,
    En,
}

/// <summary>The texts of the bot in Ukrainian and in English. Each administrator has a language (<see cref="AdminLanguages"/>).</summary>
internal sealed class Texts
{
    public static readonly Texts Uk = new(Language.Uk);
    public static readonly Texts En = new(Language.En);

    private readonly bool en;

    private Texts(Language language)
    {
        Language = language;
        en = language == Language.En;
    }

    public Language Language { get; }

    public static Texts For(Language language) => language == Language.En ? En : Uk;

    private string T(string uk, string english) => en ? english : uk;

    // Commands and buttons.
    public string CommandStatus => T("Стан сервісів", "State of the services");
    public string CommandHelp => T("Довідка", "Help");
    public string Refresh => T("🔄 Оновити", "🔄 Refresh");
    public string AllServices => T("◀ Усі сервіси", "◀ All services");
    public string JournalButton => T("📜 Журнал", "📜 Journal");
    public string OtherLanguage => en ? "🌐 Українська" : "🌐 English";
    public string Cancel => T("✖ Ні", "✖ No");
    public string DeployButton(string version) => T($"🚀 Розгорнути {version}", $"🚀 Deploy {version}");
    public string RollbackButton(string version) => T($"↩️ Відкотити на {version}", $"↩️ Roll back to {version}");
    public string ConfirmDeploy => T("✅ Так, розгорнути", "✅ Yes, deploy");
    public string ConfirmUpdate => T("✅ Так, оновити", "✅ Yes, update");
    public string ConfirmRollback => T("✅ Так, відкотити", "✅ Yes, roll back");
    public string ServiceButton(string title) => T($"📊 {title}", $"📊 {title}");

    // Access and help.
    public static string NoAccess(long userId) =>
        $"⛔ Немає доступу. Ваш Telegram ID: <code>{userId}</code>\n⛔ No access. Your Telegram ID: <code>{userId}</code>";

    public string NoAccessShort => T("⛔ Немає доступу", "⛔ No access");

    public string Help => T(
        "Бот керує сервісами цього хоста за стандартом розгортання: показує стан, розгортає нові версії з GitHub чи artifacts/ і відкочує на попередні.\n\n/status — стан сервісів\n/stats — аптайм сервера й бота, вільне місце\n/proxy — перевірка доступності бота ззовні через проксі\n/help — довідка\n\nОсновні команди — на кнопках під полем введення.",
        "The bot manages the services of this host by the deploy standard: it shows the state, deploys new versions from GitHub or artifacts/ and rolls back to previous versions.\n\n/status — state of the services\n/stats — uptime of the server and of the bot, free space\n/proxy — check the bot from outside through the proxies\n/help — help\n\nThe main commands are on the buttons under the input field.");

    // The command menu.
    public string CommandProxy => T("Перевірити проксі", "Check the proxies");
    public string MenuStatus => T("📊 Стан сервісів", "📊 Services");
    public string MenuProxy => T("🌐 Перевірити проксі", "🌐 Check the proxies");
    public string MenuHelp => T("❓ Довідка", "❓ Help");
    public string MoreButton => T("⋯ Інші команди", "⋯ More");
    public string MoreTitle => T("⋯ <b>Інші команди</b>", "⋯ <b>More</b>");
    public string MenuShown => T(
        "⌨️ Основні команди — на кнопках під полем введення. Решта — за кнопкою «Інші команди».",
        "⌨️ The main commands are on the buttons under the input field. The rest are behind the button “More”.");

    // The check of the bot from outside through the proxies (/proxy).
    public string RunAgain => T("🔄 Перевірити ще раз", "🔄 Check again");
    public string ProxyChecking => T("⏳ Перевіряю проксі… Результат з'явиться в цьому повідомленні (до хвилини).", "⏳ Checking the proxies… The result appears in this message (up to a minute).");
    public string ProxyCheckRunning => T("Перевірка вже йде. Дочекайтеся результату.", "A check is already running. Wait for the result.");
    public string ProxyCheckFailed(string reason) => T($"⚠️ Перевірка проксі завершилась з помилкою: {reason}", $"⚠️ The check of the proxies ended with an error: {reason}");
    public string NoProxies => T(
        "🌐 <b>Проксі не налаштовано</b> (<code>Reachability:Proxy</code>, <code>Reachability:Proxies</code>).\nПеревірка доступності бота ззовні вимкнена.",
        "🌐 <b>No proxy is set</b> (<code>Reachability:Proxy</code>, <code>Reachability:Proxies</code>).\nThe check of the bot from outside is off.");
    public string ProxyTitle => T("🌐 <b>Перевірка проксі</b>", "🌐 <b>Check of the proxies</b>");
    public string ProxyRole(bool main) => main ? T("головний", "main") : T("резервний", "reserve");
    public string ProxyStep(ProxyCheckStep step) => step == ProxyCheckStep.Connect
        ? T("з'єднання й вхід", "connection and login")
        : T("бот ззовні (вебхук)", "the bot from outside (webhook)");
    public string ProxySkipped => T("Інші перевірки пропущено.", "The other checks are skipped.");
    public string ProxyNoneWorks => T(
        "Жоден проксі не працює повністю: перевірка доступності бота ззовні може не працювати.",
        "No proxy works fully: the check of the bot from outside may not work.");
    public string ProxyMainWorks => T(
        "Перевірка доступності бота йде через головний проксі.",
        "The check of the bot from outside goes through the main proxy.");
    public string ProxyReserveWorks(string address) => T(
        $"Головний проксі не працює повністю: перевірка доступності бота йде через резервний ({address}).",
        $"The main proxy does not work fully: the check of the bot from outside goes through the reserve proxy ({address}).");

    // The messages of the check from outside (ReachabilityMonitor).
    public string BotReachableAgain(string down) => T(
        $"✅ Бот знову доступний ззовні. Був недоступний приблизно {down}.",
        $"✅ The bot is available from outside again. It was unavailable for about {down}.");
    public string BotUnreachable(string down, string url, string reason, string proxy) => T(
        $"🚨 <b>Бот недоступний ззовні</b> ({down}): Telegram не може доставити йому повідомлення.\nАдреса: {url}\nПричина: {reason} (перевірка через проксі {proxy})\n\n"
        + "Перевірте на сервері: <code>systemctl status nginx</code>, <code>ss -ltnp | grep 443</code>.",
        $"🚨 <b>The bot is not available from outside</b> ({down}): Telegram cannot deliver messages to it.\nAddress: {url}\nCause: {reason} (the check goes through the proxy {proxy})\n\n"
        + "Check on the server: <code>systemctl status nginx</code>, <code>ss -ltnp | grep 443</code>.");
    public string ProxyReachableAgain(string address, bool resumed) => T(
        $"✅ Проксі {address} знову доступний." + (resumed ? " Перевірку доступності бота ззовні відновлено." : ""),
        $"✅ The proxy {address} is available again." + (resumed ? " The check of the bot from outside works again." : ""));
    public string ProxyUnreachable(string address, int count, string window, string reason, string? next) => T(
        $"⚠️ <b>Проксі {address} недоступний</b> ({count} рази за {window}).\nПричина: {reason}\n\n"
        + (next is null
            ? "Жоден проксі не працює: перевірку доступності бота ззовні призупинено, доки якийсь проксі не запрацює. "
            : $"Перевірка доступності бота йде через проксі {next}. ")
        + "Перевірте на сервері з проксі: <code>systemctl status danted</code>, <code>zerotier-cli listnetworks</code>.",
        $"⚠️ <b>The proxy {address} is not available</b> ({count} times in {window}).\nCause: {reason}\n\n"
        + (next is null
            ? "No proxy works: the check of the bot from outside is paused until a proxy works. "
            : $"The check of the bot from outside goes through the proxy {next}. ")
        + "Check on the server of the proxy: <code>systemctl status danted</code>, <code>zerotier-cli listnetworks</code>.");

    /// <summary>A duration: «2 доби 5 год», «7 год 20 хв», «45 хв» (English: «2 d 5 h», «7 h 20 min», «45 min»).</summary>
    /// <param name="duration">The duration.</param>
    /// <param name="withMinutes">False: show «17 год» instead of «17 год 10 хв». The minutes stay when the duration is less than one hour.</param>
    public string Duration(TimeSpan duration, bool withMinutes = true)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        var days = (int)duration.TotalDays;
        if (days > 0)
        {
            return duration.Hours > 0
                ? T($"{days} {DaysWord(days)} {duration.Hours} год", $"{days} d {duration.Hours} h")
                : T($"{days} {DaysWord(days)}", $"{days} d");
        }

        var hours = (int)duration.TotalHours;
        if (hours > 0)
        {
            return withMinutes && duration.Minutes > 0
                ? T($"{hours} год {duration.Minutes} хв", $"{hours} h {duration.Minutes} min")
                : T($"{hours} год", $"{hours} h");
        }

        var minutes = Math.Max(duration.Minutes, 0);
        return T($"{minutes} хв", $"{minutes} min");
    }

    /// <summary>The plural forms: 1 доба, 2-4 доби, 5 and more діб (11-14 also діб).</summary>
    private static string DaysWord(int n)
    {
        if (n % 100 is >= 11 and <= 14)
        {
            return "діб";
        }

        return (n % 10) switch
        {
            1 => "доба",
            2 or 3 or 4 => "доби",
            _ => "діб",
        };
    }

    // The statistics of the host (the button «Статистика»).
    public string CommandStats => T("Аптайм і вільне місце", "Uptime and free space");
    public string MenuStats => T("📈 Статистика", "📈 Statistics");
    public string StatsTitle => T("📈 <b>Статистика</b>", "📈 <b>Statistics</b>");
    public string ServerUptime(string uptime) => T($"🖥 Сервер працює: {uptime}", $"🖥 The server runs: {uptime}");
    public string BotUptime(string uptime, string version) => T($"🤖 Бот працює: {uptime} (версія {version})", $"🤖 The bot runs: {uptime} (version {version})");
    public string DiskFree(string path, long free, long total) => T(
        $"💾 Диск <code>{path}</code>: вільно {Size(free)} із {Size(total)} ({Percent(free, total)}%)",
        $"💾 Disk <code>{path}</code>: {Size(free)} free of {Size(total)} ({Percent(free, total)}%)");
    public string NoDisks => T("💾 Диск: немає даних", "💾 Disk: no data");

    private static long Percent(long part, long whole) => whole <= 0 ? 0 : part * 100 / whole;

    /// <summary>A size in bytes: «512 Б», «23.4 ГБ» (English: «512 B», «23.4 GB»).</summary>
    public string Size(long bytes)
    {
        string[] units = en ? ["B", "KB", "MB", "GB", "TB"] : ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        var value = (double)Math.Max(bytes, 0);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{(long)value} {units[0]}" : $"{value.ToString("0.0", CultureInfo.InvariantCulture)} {units[unit]}";
    }

    // The start and the stop of the bot (LifecycleNotifier).
    public string BotStarted(string version) => T($"🟢 Бот запущено. Версія {version}.", $"🟢 The bot started. Version {version}.");
    public string PreviousVersion(string version) => T($"\nПопередня версія: {version}.", $"\nPrevious version: {version}.");
    public string PreviousRunCrashed(string version, string? since) => T(
        $"\n⚠️ Попередній запуск ({version}{(since is null ? "" : " з " + since)}) завершився без штатної зупинки: "
        + "збій, примусова зупинка або перезавантаження сервера. Деталі: <code>journalctl -u ops-bot</code>.",
        $"\n⚠️ The previous run ({version}{(since is null ? "" : " since " + since)}) did not stop correctly: "
        + "a crash, a forced stop or a restart of the server. Details: <code>journalctl -u ops-bot</code>.");
    public string BotStopping(string version, string? uptime) => T(
        $"🔴 Бот зупиняється (версія {version}{(uptime is null ? "" : ", працював " + uptime)}).",
        $"🔴 The bot is stopping (version {version}{(uptime is null ? "" : ", ran for " + uptime)}).");

    // The announcement of a new build from the GitHub webhook.
    public string ReleaseAnnounced(string repository, string tag, string? commit)
    {
        var at = commit is null ? "" : $" (<code>{commit}</code>)";
        return T($"🆕 Готова нова збірка <b>{repository}</b> {tag}{at}.", $"🆕 A new build is ready: <b>{repository}</b> {tag}{at}.");
    }

    public string ReleaseHint => T(
        "Покладіть артефакт у artifacts/ сервісу: після цього бот запропонує розгорнути.",
        "Put the artifact in artifacts/ of the service: then the bot offers to deploy it.");

    public string ReleaseUpdateHint => T(
        "Кнопка завантажить реліз, розгорне його й перевірить. Якщо він не запрацює, повернеться попередній.",
        "The button downloads the release, deploys it and examines it. If it does not work, the previous release runs again.");

    public string UpdateButton(string version) => version == PendingRequest.Latest
        ? T("⬆️ Останній реліз з GitHub", "⬆️ Latest release from GitHub")
        : T($"⬆️ Оновити до {version}", $"⬆️ Update to {version}");

    public string ChangesSince(string? since) => since is null ? T("Зміни", "Changes") : T($"Зміни після {since}", $"Changes since {since}");

    // The overview and the card.
    public string Services => T("Сервіси", "Services");
    public string NoServices(string file) => T($"Немає сервісів. Додайте id у {file}.", $"No services. Add the ids to {file}.");
    public string NoRelease => T("немає релізу", "no release");
    public string NewArtifactShort(string version) => T($"⬆️ доступна {version}", $"⬆️ {version} available");
    public string Unit(UnitState? unit, TimeZoneInfo zone)
    {
        if (unit is null)
        {
            return T("Юніт: systemctl не відповідає", "Unit: systemctl gives no answer");
        }

        if (unit.LoadState == "not-found")
        {
            return T("Юніт: не встановлено", "Unit: not installed");
        }

        var since = unit.Since is { } time ? T(" з ", " since ") + Date(time, zone) : "";
        return T("Юніт: ", "Unit: ") + $"{unit.ActiveState} ({unit.SubState}){since}" + T($", перезапусків {unit.Restarts}", $", restarts {unit.Restarts}");
    }

    public string Health(HealthResult health) => "Health: " + health.Issue switch
    {
        HealthIssue.None => T($"✅ HTTP {health.Status} за {health.Milliseconds} мс", $"✅ HTTP {health.Status} in {health.Milliseconds} ms"),
        HealthIssue.HttpStatus => $"❌ HTTP {health.Status}",
        HealthIssue.NoConnection => T("❌ немає з'єднання", "❌ no connection"),
        HealthIssue.NoAnswer => T("❌ немає відповіді", "❌ no answer"),
        HealthIssue.WrongVersion => T($"❌ працює не версія {health.Detail}", $"❌ the running version is not {health.Detail}"),
        _ => "?",
    };

    public string ActiveVersion(string? version) => T("Версія: ", "Version: ") + (version is null ? NoRelease : $"<b>{version}</b>");
    public string PreviousReleases(IEnumerable<string> versions) => T("Попередні: ", "Previous: ") + string.Join(", ", versions);
    public string NewArtifact(string version) => T($"📦 Новий артефакт: <b>{version}</b>", $"📦 New artifact: <b>{version}</b>");
    public string Waiting(PendingRequest request) => request.Action switch
    {
        DeployAction.Deploy => T($"⏳ Виконується розгортання {request.Version}", $"⏳ Deploy of {request.Version} is running"),
        DeployAction.Update => T($"⏳ Виконується оновлення до {VersionName(request)}", $"⏳ Update to {VersionName(request)} is running"),
        _ => T($"⏳ Виконується відкат на {request.Version}", $"⏳ Rollback to {request.Version} is running"),
    };

    public string JournalTitle(string title) => T($"<b>{title}</b> — журнал", $"<b>{title}</b> — journal");
    public string NoJournal => T("Журнал недоступний (journalctl не відповідає).", "The journal is not available (journalctl gives no answer).");

    // Before a deploy or a rollback.
    public string AskDeploy(string title, string version, string? active) => active is null
        ? T($"Розгорнути <b>{title}</b> {version}? Активного релізу немає.", $"Deploy <b>{title}</b> {version}? There is no active release.")
        : T($"Розгорнути <b>{title}</b> {version}? Зараз працює {active}.", $"Deploy <b>{title}</b> {version}? Now {active} runs.");

    public string AskUpdate(string title, string version, string? active, string repository)
    {
        var target = version == PendingRequest.Latest ? T("останнього релізу", "the latest release") : version;
        return T($"Оновити <b>{title}</b> до {target} з GitHub ({repository})? ", $"Update <b>{title}</b> to {target} from GitHub ({repository})? ")
            + (active is null ? T("Активного релізу немає.", "There is no active release.") : T($"Зараз працює {active}.", $"Now {active} runs."));
    }

    public string AskRollback(string title, string version, string active) =>
        T($"Відкотити <b>{title}</b> на {version}? Зараз працює {active}.", $"Roll back <b>{title}</b> to {version}? Now {active} runs.");

    public string ChangesToDeploy => T("Зміни", "Changes");
    public string ChangesToRemove => T("Буде скасовано", "To be removed");
    public string ChangesDeployed => T("Зміни", "Changes");
    public string ChangesNotDeployed => T("Не розгорнуто", "Not deployed");
    public string ChangesRemoved => T("Скасовано", "Removed");
    public string ChangesNotRemoved => T("Не скасовано", "Not removed");
    public string NoChangeList => T("Список змін недоступний.", "The list of changes is not available.");
    public string NoChanges => T("Змін у цьому сервісі немає.", "No changes in this service.");
    public string More(int count) => T($"… і ще {count}", $"… and {count} more");

    public string Queued(PendingRequest request, string title) => request.Action switch
    {
        DeployAction.Deploy => T($"⏳ Розгортання <b>{title}</b> {request.Version} у черзі. Результат прийде окремим повідомленням.",
            $"⏳ Deploy of <b>{title}</b> {request.Version} is in the queue. The result comes in a separate message."),
        DeployAction.Update => T($"⏳ Оновлення <b>{title}</b> до {VersionName(request)} з GitHub у черзі. Результат прийде окремим повідомленням.",
            $"⏳ Update of <b>{title}</b> to {VersionName(request)} from GitHub is in the queue. The result comes in a separate message."),
        _ => T($"⏳ Відкат <b>{title}</b> на {request.Version} у черзі. Результат прийде окремим повідомленням.",
            $"⏳ Rollback of <b>{title}</b> to {request.Version} is in the queue. The result comes in a separate message."),
    };

    private string VersionName(PendingRequest request) =>
        request.Version == PendingRequest.Latest ? T("останнього релізу", "the latest release") : request.Version;

    public string AlreadyLatest(string title, string version) =>
        T($"ℹ️ <b>{title}</b>: {version} — останній реліз, оновлювати нічого.", $"ℹ️ <b>{title}</b>: {version} is the latest release, there is nothing to update.");

    public string Busy => T("Для цього сервісу вже виконується запит.", "A request for this service is already running.");
    public string Outdated => T("Стан змінився, оновіть картку.", "The state changed, refresh the card.");
    public string UnknownService => T("Сервісу немає в списку.", "The service is not in the list.");

    // After a deploy or a rollback.
    public string Headline(PendingRequest request, string title, int exitCode)
    {
        var (v, from) = (VersionName(request), request.From ?? "—");
        // An update ends with a deploy: the results are the same.
        var action = request.Action == DeployAction.Update ? DeployAction.Deploy : request.Action;
        return (action, exitCode) switch
        {
            (DeployAction.Deploy, 0) => T($"✅ <b>{title}</b>: розгорнуто {v} (було {from}).", $"✅ <b>{title}</b>: {v} is deployed (was {from})."),
            (DeployAction.Deploy, 1) => T($"❌ <b>{title}</b>: розгортання {v} не виконано, сервіс не змінено.", $"❌ <b>{title}</b>: deploy of {v} did not run, the service did not change."),
            (DeployAction.Deploy, 2) => T($"⚠️ <b>{title}</b>: розгортання {v} не вдалося, повернуто {from}.", $"⚠️ <b>{title}</b>: deploy of {v} failed, {from} runs again."),
            (DeployAction.Rollback, 0) => T($"↩️ <b>{title}</b>: відкочено на {v} (було {from}).", $"↩️ <b>{title}</b>: rolled back to {v} (was {from})."),
            (DeployAction.Rollback, 1) => T($"❌ <b>{title}</b>: відкат на {v} не виконано, сервіс не змінено.", $"❌ <b>{title}</b>: rollback to {v} did not run, the service did not change."),
            (DeployAction.Rollback, 2) => T($"⚠️ <b>{title}</b>: реліз {v} не працює, повернуто {from}.", $"⚠️ <b>{title}</b>: release {v} does not work, {from} runs again."),
            (_, 3) => T($"🆘 <b>{title}</b>: сервіс не працює після {(action == DeployAction.Deploy ? "розгортання" : "відкату")} {v}. Потрібне втручання.",
                $"🆘 <b>{title}</b>: the service does not work after the {(action == DeployAction.Deploy ? "deploy" : "rollback")} of {v}. Action is necessary."),
            (_, 124 or 137) => T($"⌛ <b>{title}</b>: {v} — час вийшов, перевірте стан.", $"⌛ <b>{title}</b>: {v} — the time limit passed, examine the state."),
            (_, 126) => T($"❌ <b>{title}</b>: ops-runner відхилив запит {v}.", $"❌ <b>{title}</b>: ops-runner rejected the request {v}."),
            _ => T($"❌ <b>{title}</b>: {v} — код завершення {exitCode}.", $"❌ <b>{title}</b>: {v} — exit code {exitCode}."),
        };
    }

    /// <summary>The cause of a failure by the code of "@result" (template/deploy.sh).</summary>
    public string Reason(string? code) => code switch
    {
        "locked" => T("інший деплой цього сервісу ще виконується", "another deploy of this service is running"),
        "no-artifact" => T("немає файлу артефакту", "the artifact file is missing"),
        "no-checksum" => T("немає файлу контрольної суми", "the checksum file is missing"),
        "checksum" => T("контрольна сума не збігається", "the checksum does not match"),
        "extract" => T("архів пошкоджений", "the archive is damaged"),
        "not-a-release" => T("архів не є релізом цього сервісу", "the archive is not a release of this service"),
        "active" => T("ця версія вже активна", "this version is already active"),
        "exists" => T("реліз цієї версії вже є на сервері", "a release of this version is already on the server"),
        "not-newer" => T("версія не новіша за активну", "the version is not newer than the active version"),
        "config-missing" => T("немає файлу конфігурації", "a configuration file is missing"),
        "hook-failed" => T("підготовка релізу (pre-switch) не вдалася", "the preparation of the release (pre-switch) failed"),
        "rolled-back" or "target-failed" => T("смоктест не пройдено", "the smoke test failed"),
        "first-failed" => T("смоктест не пройдено; попереднього релізу немає, сервіс зупинено", "the smoke test failed; there is no previous release, the service is stopped"),
        "both-failed" => T("смоктест не пройдено, і попередній реліз теж не працює", "the smoke test failed, and the previous release also does not work"),
        "no-active" => T("немає активного релізу", "there is no active release"),
        "no-previous" => T("немає попереднього релізу", "there is no previous release"),
        "no-release" => T("немає такого релізу", "there is no such release"),
        "rejected" => T("запит не пройшов перевірку ops-runner", "the request did not pass the checks of ops-runner"),
        "timeout" => T("розгортання не завершилося вчасно", "the deploy did not end in time"),
        "no-repo" => T("у service.env сервісу немає GITHUB_REPO", "service.env of the service has no GITHUB_REPO"),
        "download" => T("не вдалося завантажити реліз з GitHub", "cannot download the release from GitHub"),
        "no-artifacts" => T("немає каталогу artifacts/ або запису в нього", "artifacts/ is missing or not writable"),
        "not-root" or "no-config" or "bad-config" or "usage" => T("помилка налаштування deploy.sh", "deploy.sh is not configured correctly"),
        null => T("невідома (deploy.sh не дав результату)", "unknown (deploy.sh gave no result)"),
        _ => code,
    };

    public string ReasonLine(string reason, string? detail) =>
        T("Причина: ", "Cause: ") + Html.Escape(reason) + (detail is null ? "" : $": <code>{Html.Escape(Html.Cut(detail, 300))}</code>");

    public string ServiceJournal => T("Журнал сервісу:", "Journal of the service:");
    public string DeployOutput => T("Вивід deploy.sh:", "Output of deploy.sh:");
    public string Lost(PendingRequest request, string title) =>
        T($"⌛ <b>{title}</b>: запит {request.Version} без результату — ops-runner не відповів. Перевірте ops-runner.path на хості.",
          $"⌛ <b>{title}</b>: the request {request.Version} has no result — ops-runner gave no answer. Examine ops-runner.path on the host.");

    // The monitoring.
    public string Down(string title, string health) => T($"🔴 <b>{title}</b> не працює. {health}", $"🔴 <b>{title}</b> does not work. {health}");
    public string Up(string title) => T($"🟢 <b>{title}</b> знову працює.", $"🟢 <b>{title}</b> works again.");
    public string ArtifactArrived(string title, string version, string? active) => active is null
        ? T($"📦 <b>{title}</b>: новий артефакт {version}.", $"📦 <b>{title}</b>: new artifact {version}.")
        : T($"📦 <b>{title}</b>: новий артефакт {version} (працює {active}).", $"📦 <b>{title}</b>: new artifact {version} ({active} runs).");

    public string ChangeText(Change change) => en ? change.En : change.Uk;

    public static string Date(DateTimeOffset time, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(time, zone).ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);
}
