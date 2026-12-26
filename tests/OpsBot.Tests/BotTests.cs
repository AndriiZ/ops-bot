using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OpsBot.Chat;
using OpsBot.Services;
using Telegram.Bot;

namespace OpsBot.Tests;

/// <summary>The bot with a fake Bot API, a fake systemctl and a fake health address.</summary>
public sealed class BotTests : IAsyncLifetime
{
    private const long Admin = 1001;
    private const long Stranger = 2002;
    private const string Secret = "test-secret";
    private const string GitHubSecret = "github-secret-github-secret-github-secret";
    private const string GitHubRepository = "AndriiZ/ops-bot";

    private readonly HostLayout host = new();
    private readonly FakeTelegram telegram = new();
    private readonly FakeProxyCheck proxyCheck = new();
    private WebApplicationFactory<Program> factory = null!;
    private HttpClient client = null!;

    public ValueTask InitializeAsync()
    {
        var root = host.Service(active: "1.0.0.11", releases: ["1.0.0.10", "1.0.0.11"]);
        HostLayout.WriteChanges(Path.Combine(root, "v1.0.0.11"), "1.0.0.11", (11, "Шаблони сповіщень", "Notification templates"));
        host.Artifact("demo", "1.0.0.12", (12, "Сервер під systemd", "The server runs under systemd"), (11, "Шаблони сповіщень", "Notification templates"));

        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Bot:Token", "123456:TEST");
            builder.UseSetting("Bot:WebhookSecret", Secret);
            builder.UseSetting("Bot:AdminIds:0", Admin.ToString());
            builder.UseSetting("Ops:MonitorInterval", "01:00:00");
            builder.UseSetting("Bot:NotifyLifecycle", "false");
            builder.UseSetting("GitHub:WebhookSecret", GitHubSecret);
            builder.UseSetting("GitHub:Repository", GitHubRepository);
            foreach (var (key, value) in host.Settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ITelegramBotClient>(new TelegramBotClient("123456:TEST", new HttpClient(telegram)));
                services.AddSingleton<ISystemCommands>(new FakeSystem());
                services.AddSingleton<IProxyCheck>(proxyCheck);
                services.AddSingleton<IHostStats>(new FakeHostStats());
                services.AddHttpClient(ServiceInspector.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new FakeHealth("1.0.0.11"));
            });
        });
        client = factory.CreateClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await factory.DisposeAsync();
        host.Dispose();
    }

    [Fact]
    public async Task Webhook_NeedsTheSecret()
    {
        using var content = new StringContent("{\"update_id\":1}", Encoding.UTF8, "application/json");
        var response = await client.PostAsync("/telegram/webhook", content, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        var health = await client.GetFromJsonAsync<JsonElement>("/health", Token);
        Assert.Equal("ok", health.GetProperty("status").GetString());
        Assert.Equal("disabled", health.GetProperty("webhook").GetString());
    }

    [Fact]
    public async Task AStranger_GetsOnlyTheId()
    {
        await SendAsync(Message(Stranger, "/start"));
        var answer = await telegram.WaitAsync("sendMessage");
        Assert.Contains($"<code>{Stranger}</code>", answer.Text);

        await SendAsync(Message(Stranger, "/status"));
        await SendAsync(Message(Stranger, "/proxy"));
        await SendAsync(Callback(Stranger, "D:demo:1.0.0.12"));
        await SendAsync(Callback(Stranger, "px:run"));
        await SendAsync(Callback(Stranger, "U:demo:1.0.0.13"));
        await telegram.WaitAsync("answerCallbackQuery");
        Assert.Empty(Directory.GetFiles(host.Requests));
        Assert.Empty(proxyCheck.Starts);
    }

    [Fact]
    public async Task TheStart_SendsTheMenuAndTheOverview()
    {
        await SendAsync(Message(Admin, "/start"));
        var menu = await telegram.WaitAsync("sendMessage");
        Assert.Contains("Основні команди", menu.Text);
        Assert.Equal(["📊 Стан сервісів", "📈 Статистика", "🌐 Перевірити проксі", "❓ Довідка", "⋯ Інші команди"], Buttons(menu, "keyboard"));
        Assert.Contains("<b>Сервіси</b>", (await telegram.WaitAsync("sendMessage")).Text);
        Assert.Contains("1001", File.ReadAllText(Path.Combine(host.State, "menu-versions.json")));
    }

    [Fact]
    public async Task AMenuButton_RunsTheCommand()
    {
        await SendAsync(Message(Admin, "📊 Стан сервісів"));
        Assert.Contains("<b>Сервіси</b>", (await telegram.WaitAsync("sendMessage")).Text);
        await telegram.WaitAsync("sendMessage");

        await SendAsync(Message(Admin, "⋯ Інші команди"));
        var more = await telegram.WaitAsync("sendMessage");
        Assert.Contains("Інші команди", more.Text);
        Assert.Equal(["🌐 English"], Buttons(more, "inline_keyboard"));
        Assert.Contains("\"callback_data\":\"cmd:lang\"", more.Body);

        // The labels of the buttons change with the language.
        await SendAsync(Callback(Admin, "cmd:lang"));
        var menu = await telegram.WaitAsync("sendMessage");
        Assert.Equal(["📊 Services", "📈 Statistics", "🌐 Check the proxies", "❓ Help", "⋯ More"], Buttons(menu, "keyboard"));
        Assert.Contains("<b>Services</b>", (await telegram.WaitAsync("sendMessage")).Text);

        // The button of the other language works too.
        await SendAsync(Message(Admin, "❓ Довідка"));
        Assert.Contains("/proxy", (await telegram.WaitAsync("sendMessage")).Text);
    }

    [Fact]
    public async Task TheMenu_IsSentOnlyOnce()
    {
        await SendAsync(Message(Admin, "/status"));
        Assert.Contains("<b>Сервіси</b>", (await telegram.WaitAsync("sendMessage")).Text);
        Assert.Contains("Основні команди", (await telegram.WaitAsync("sendMessage")).Text);

        await SendAsync(Message(Admin, "/status"));
        Assert.Contains("<b>Сервіси</b>", (await telegram.WaitAsync("sendMessage")).Text);
        await Task.Delay(300, Token);
        Assert.Equal(3, telegram.Count("sendMessage"));
    }

    [Fact]
    public async Task TheStatistics_ShowTheUptimeAndTheFreeSpace()
    {
        // The menu button, in the language of the administrator.
        await SendAsync(Message(Admin, "📈 Статистика"));
        var card = await telegram.WaitAsync("sendMessage");
        Assert.Contains("📈 <b>Статистика</b>", card.Text);
        Assert.Contains("🖥 Сервер працює: 12 діб 3 год", card.Text);
        Assert.Contains($"🤖 Бот працює: 2 год 5 хв (версія {AppVersion.Current})", card.Text);
        Assert.Contains("💾 Диск <code>/opt</code>: вільно 23.4 ГБ із 50.0 ГБ (46%)", card.Text);
        Assert.Contains("💾 Диск <code>/</code>: вільно 512 Б із 2.0 КБ (25%)", card.Text);
        Assert.Contains("\"callback_data\":\"st\"", card.Body);
        await telegram.WaitAsync("sendMessage");

        // The command and the button «Оновити» change the same message.
        await SendAsync(Message(Admin, "/stats"));
        Assert.Contains("🖥 Сервер працює", (await telegram.WaitAsync("sendMessage")).Text);
        await SendAsync(Callback(Admin, "st"));
        Assert.Contains("💾 Диск <code>/opt</code>", (await telegram.WaitAsync("editMessageText")).Text);

        // The other language.
        await SendAsync(Callback(Admin, "lang"));
        await telegram.WaitAsync("editMessageText");
        await SendAsync(Callback(Admin, "st"));
        var english = (await telegram.WaitAsync("editMessageText")).Text;
        Assert.Contains("🖥 The server runs: 12 d 3 h", english);
        Assert.Contains("💾 Disk <code>/opt</code>: 23.4 GB free of 50.0 GB (46%)", english);
    }

    [Fact]
    public async Task TheProxyCheck_StartsFromTheCommandAndTheButton()
    {
        await SendAsync(Message(Admin, "/proxy"));
        Assert.Contains("Перевіряю проксі", (await telegram.WaitAsync("sendMessage")).Text);
        await telegram.WaitAsync("sendMessage");
        await UntilAsync(() => proxyCheck.Starts.Count == 1);
        Assert.Equal((Admin, 9, Language.Uk), Assert.Single(proxyCheck.Starts));

        // The button "Check again" starts the check in the same message.
        await SendAsync(Callback(Admin, "px:run"));
        Assert.Contains("Перевіряю проксі", (await telegram.WaitAsync("editMessageText")).Text);
        await telegram.WaitAsync("answerCallbackQuery");
        Assert.Equal((Admin, 7, Language.Uk), proxyCheck.Starts.Last());

        // Only one check at a time.
        proxyCheck.IsRunning = true;
        await SendAsync(Callback(Admin, "px:run"));
        Assert.Equal("Перевірка вже йде. Дочекайтеся результату.", (await telegram.WaitAsync("answerCallbackQuery")).Json.GetProperty("text").GetString());
        Assert.Equal(2, proxyCheck.Starts.Count);

        // The command during a check.
        await SendAsync(Message(Admin, "/proxy"));
        Assert.Contains("Перевіряю проксі", (await telegram.WaitAsync("sendMessage")).Text);
        Assert.Contains("Перевірка вже йде", (await telegram.WaitAsync("editMessageText")).Text);
    }

    [Fact]
    public async Task APublishedRelease_IsAnnouncedOnce()
    {
        using (var first = await PostGitHubAsync("release", ReleaseJson("v1.0.0.13")))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        var announcement = await telegram.WaitAsync("sendMessage");
        Assert.Contains("🆕 Готова нова збірка <b>AndriiZ/ops-bot</b> v1.0.0.13 (<code>0123456789ab</code>).", announcement.Text);
        Assert.Contains("<b>Зміни після v1.0.0.12</b> (2):\n• Перша зміна\n• Друга зміна", announcement.Text);

        // GitHub can send the same event again.
        using (var again = await PostGitHubAsync("release", ReleaseJson("v1.0.0.13")))
        {
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        }

        await Task.Delay(300, Token);
        Assert.Equal(1, telegram.Count("sendMessage"));
    }

    [Fact]
    public async Task TheAnnouncement_OffersToUpdate()
    {
        using (var response = await PostGitHubAsync("release", ReleaseJson("v1.0.0.13")))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        // The repository is GITHUB_REPO of the service "demo": one button downloads and deploys the release.
        var announcement = await telegram.WaitAsync("sendMessage");
        Assert.Contains("Кнопка завантажить реліз, розгорне його й перевірить", announcement.Text);
        Assert.Equal(["⬆️ Оновити до 1.0.0.13"], Buttons(announcement, "inline_keyboard"));
        Assert.Contains("\"callback_data\":\"U:demo:1.0.0.13\"", announcement.Body);

        // 1.0.0.11 is the active version: no button.
        using var other = await PostGitHubAsync("release", ReleaseJson("v1.0.0.11"));
        var plain = await telegram.WaitAsync("sendMessage");
        Assert.Contains("Покладіть артефакт у artifacts/ сервісу", plain.Text);
        Assert.DoesNotContain("inline_keyboard", plain.Body);
    }

    [Fact]
    public async Task TheAnnouncement_OfTheRepositoryOfAService()
    {
        // GitHub:Repository is another repository, but the service has this one in GITHUB_REPO.
        var file = Path.Combine(host.Opt, "demo", "configs", "service.env");
        File.WriteAllText(file, File.ReadAllText(file).Replace(GitHubRepository, "AndriiZ/private-bot"));

        using var response = await PostGitHubAsync("release", ReleaseJson("v1.0.0.13", repository: "AndriiZ/private-bot"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["⬆️ Оновити до 1.0.0.13"], Buttons(await telegram.WaitAsync("sendMessage"), "inline_keyboard"));
    }

    [Fact]
    public async Task TheUpdateButton_MakesTheRequestAndTellsTheResult()
    {
        await SendAsync(Callback(Admin, "U:demo:1.0.0.13"));
        Assert.Contains("Оновлення <b>Demo service</b> до 1.0.0.13 з GitHub у черзі", (await telegram.WaitAsync("editMessageText")).Text);
        var request = Assert.Single(Directory.GetFiles(host.Requests, "*.req"));
        Assert.Equal("update demo 1.0.0.13\n", File.ReadAllText(request));

        // A second press while the request waits.
        await telegram.WaitAsync("answerCallbackQuery");
        await SendAsync(Callback(Admin, "U:demo:1.0.0.13"));
        Assert.Equal("Для цього сервісу вже виконується запит.", (await telegram.WaitAsync("answerCallbackQuery")).Json.GetProperty("text").GetString());

        host.Artifact("demo", "1.0.0.13", (13, "Нова зміна", "A new change"));
        await FinishAsync(request, 0, "@version 1.0.0.13\n@result ok v1.0.0.13\n");

        var result = await telegram.WaitAsync("sendMessage");
        Assert.Contains("✅ <b>Demo service</b>: розгорнуто 1.0.0.13 (було 1.0.0.11).", result.Text);
        Assert.Contains("• Нова зміна", result.Text);
        // ServiceMonitor does not announce this artifact again.
        Assert.Contains("1.0.0.13", File.ReadAllText(Path.Combine(host.State, "reported-artifacts")));
        Assert.Empty(Directory.GetFiles(host.Results));
    }

    [Fact]
    public async Task TheCard_UpdatesToTheLatestRelease()
    {
        await SendAsync(Callback(Admin, "s:demo"));
        Assert.Contains("\"callback_data\":\"u:demo:latest\"", (await telegram.WaitAsync("editMessageText")).Body);

        await SendAsync(Callback(Admin, "u:demo:latest"));
        var question = await telegram.WaitAsync("editMessageText");
        Assert.Contains("Оновити <b>Demo service</b> до останнього релізу з GitHub (AndriiZ/ops-bot)? Зараз працює 1.0.0.11.", question.Text);
        Assert.Empty(Directory.GetFiles(host.Requests));

        await SendAsync(Callback(Admin, "U:demo:latest"));
        await telegram.WaitAsync("editMessageText");
        var request = Assert.Single(Directory.GetFiles(host.Requests, "*.req"));
        Assert.Equal("update demo latest\n", File.ReadAllText(request));

        // ops-runner tells the version of the latest release.
        await FinishAsync(request, 1, "@version 1.0.0.11\n@result active v1.0.0.11 уже активний\n");
        Assert.Contains("ℹ️ <b>Demo service</b>: 1.0.0.11 — останній реліз, оновлювати нічого.", (await telegram.WaitAsync("sendMessage")).Text);
    }

    [Fact]
    public async Task AFailedDownload_ShowsTheCause()
    {
        await SendAsync(Callback(Admin, "U:demo:1.0.0.13", "en"));
        await telegram.WaitAsync("editMessageText");
        var request = Assert.Single(Directory.GetFiles(host.Requests, "*.req"));
        await FinishAsync(request, 1, "@result download demo-1.0.0.13.tar.gz: curl: (22) The requested URL returned error: 404\n");

        var result = await telegram.WaitAsync("sendMessage");
        Assert.Contains("❌ <b>Demo service</b>: deploy of 1.0.0.13 did not run, the service did not change.", result.Text);
        Assert.Contains("Cause: cannot download the release from GitHub: <code>demo-1.0.0.13.tar.gz: curl: (22) The requested URL returned error: 404</code>", result.Text);
        Assert.DoesNotContain("changes", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["📊 Demo service"], Buttons(result, "inline_keyboard"));
    }

    [Theory]
    [InlineData("U:demo:1.0.0.11", "Стан змінився, оновіть картку.")]
    [InlineData("f:demo:1.0.0.13", "Стан змінився, оновіть картку.")]
    [InlineData("U:other:1.0.0.13", "Сервісу немає в списку.")]
    [InlineData("U:demo:1.0.0.1;rm", "Сервісу немає в списку.")]
    public async Task TheUpdateButton_RefusesAWrongTarget(string data, string answer)
    {
        await SendAsync(Callback(Admin, data));

        Assert.Equal(answer, (await telegram.WaitAsync("answerCallbackQuery")).Json.GetProperty("text").GetString());
        Assert.Empty(Directory.GetFiles(host.Requests));
    }

    [Fact]
    public async Task TheAnnouncement_InTheLanguageOfTheAdministrator()
    {
        await SendAsync(Message(Admin, "/status", "en"));
        await telegram.WaitAsync("sendMessage");
        await telegram.WaitAsync("sendMessage");

        using var response = await PostGitHubAsync("release", ReleaseJson("v1.0.0.13"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var announcement = await telegram.WaitAsync("sendMessage");
        Assert.Contains("🆕 A new build is ready: <b>AndriiZ/ops-bot</b> v1.0.0.13", announcement.Text);
        Assert.Contains("<b>Changes since v1.0.0.12</b> (2):\n• First change\n• Second change", announcement.Text);
    }

    [Fact]
    public async Task TheGitHubWebhook_NeedsTheSignature()
    {
        using var response = await PostGitHubAsync("release", ReleaseJson("v1.0.0.13"), secret: "wrong-secret-wrong-secret-wrong-secret");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await Task.Delay(300, Token);
        Assert.Equal(0, telegram.Count("sendMessage"));
    }

    [Theory]
    [InlineData("ping", "v1.0.0.13", "published", false, GitHubRepository)]
    [InlineData("release", "build-9", "published", false, GitHubRepository)]
    [InlineData("release", "v1.0.0.13", "deleted", false, GitHubRepository)]
    [InlineData("release", "v1.0.0.13", "published", true, GitHubRepository)]
    [InlineData("release", "v1.0.0.13", "published", false, "other/repo")]
    public async Task TheGitHubWebhook_IgnoresOtherEvents(string eventName, string tag, string action, bool draft, string repository)
    {
        using var response = await PostGitHubAsync(eventName, ReleaseJson(tag, action, draft, repository));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await Task.Delay(300, Token);
        Assert.Equal(0, telegram.Count("sendMessage"));
    }

    [Fact]
    public async Task TheOverview_InTheLanguageOfTelegram()
    {
        await SendAsync(Message(Admin, "/status", "en"));
        var overview = await telegram.WaitAsync("sendMessage");
        Assert.Contains("<b>Services</b>", overview.Text);
        Assert.Contains("🟢 <b>Demo service</b> · 1.0.0.11 · ⬆️ 1.0.0.12 available", overview.Text);

        await SendAsync(Callback(Admin, "lang"));
        Assert.Contains("<b>Сервіси</b>", (await telegram.WaitAsync("editMessageText")).Text);
    }

    [Fact]
    public async Task TheDeploy_ShowsTheChangesBeforeAndAfter()
    {
        await SendAsync(Callback(Admin, "s:demo"));
        var card = await telegram.WaitAsync("editMessageText");
        Assert.Contains("Health: ✅ HTTP 200", card.Text);
        Assert.Contains("\"callback_data\":\"d:demo:1.0.0.12\"", card.Body);
        Assert.Contains("\"callback_data\":\"r:demo:1.0.0.10\"", card.Body);

        await SendAsync(Callback(Admin, "d:demo:1.0.0.12"));
        var ask = await telegram.WaitAsync("editMessageText");
        Assert.Contains("Розгорнути <b>Demo service</b> 1.0.0.12? Зараз працює 1.0.0.11.", ask.Text);
        Assert.Contains("<b>Зміни</b> (1):\n• Сервер під systemd", ask.Text);
        Assert.DoesNotContain("Шаблони сповіщень", ask.Text);

        await SendAsync(Callback(Admin, "D:demo:1.0.0.12"));
        Assert.Contains("у черзі", (await telegram.WaitAsync("editMessageText")).Text);
        var request = Assert.Single(Directory.GetFiles(host.Requests, "*.req"));
        Assert.Equal("deploy demo 1.0.0.12\n", File.ReadAllText(request));

        // ops-runner: the smoke test failed, deploy.sh went back to the previous release.
        var id = Path.GetFileNameWithoutExtension(request);
        File.Delete(request);
        await File.WriteAllTextAsync(Path.Combine(host.Results, id + ".log"), """
            [2026-10-21 10:00:00] Деплой demo v1.0.0.12
            @journal-begin
            Unhandled exception. Npgsql.NpgsqlException: Failed to connect to 127.0.0.1:5432
            @journal-end
            @result rolled-back http://health.test/demo не відповідає 2xx
            """, Token);
        await File.WriteAllTextAsync(Path.Combine(host.Results, id + ".done"), "2\n", Token);

        var result = await telegram.WaitAsync("sendMessage");
        Assert.Contains("⚠️ <b>Demo service</b>: розгортання 1.0.0.12 не вдалося, повернуто 1.0.0.11.", result.Text);
        Assert.Contains("Причина: смоктест не пройдено: <code>http://health.test/demo не відповідає 2xx</code>", result.Text);
        Assert.Contains("<b>Не розгорнуто</b> (1):\n• Сервер під systemd", result.Text);
        Assert.Contains("Npgsql.NpgsqlException: Failed to connect", result.Text);
        Assert.Empty(Directory.GetFiles(host.Results));
    }

    [Fact]
    public async Task TheRollback_ShowsTheRemovedChanges()
    {
        await SendAsync(Callback(Admin, "r:demo:1.0.0.10", "en"));
        var ask = await telegram.WaitAsync("editMessageText");
        Assert.Contains("Roll back <b>Demo service</b> to 1.0.0.10? Now 1.0.0.11 runs.", ask.Text);
        Assert.Contains("<b>To be removed</b> (1):\n• Notification templates", ask.Text);

        await SendAsync(Callback(Admin, "R:demo:1.0.0.10", "en"));
        await telegram.WaitAsync("editMessageText");
        var request = Assert.Single(Directory.GetFiles(host.Requests, "*.req"));
        Assert.Equal("rollback demo 1.0.0.10\n", File.ReadAllText(request));

        var id = Path.GetFileNameWithoutExtension(request);
        File.Delete(request);
        await File.WriteAllTextAsync(Path.Combine(host.Results, id + ".log"), "@result ok v1.0.0.10\n", Token);
        await File.WriteAllTextAsync(Path.Combine(host.Results, id + ".done"), "0\n", Token);
        var result = await telegram.WaitAsync("sendMessage");
        Assert.Contains("↩️ <b>Demo service</b>: rolled back to 1.0.0.10 (was 1.0.0.11).", result.Text);
        Assert.Contains("<b>Removed</b> (1):\n• Notification templates", result.Text);
        Assert.DoesNotContain("Cause", result.Text);
    }

    [Fact]
    public async Task AnOutdatedButton_DoesNotMakeARequest()
    {
        await SendAsync(Callback(Admin, "D:demo:1.0.0.99"));
        Assert.Equal("Стан змінився, оновіть картку.", (await telegram.WaitAsync("answerCallbackQuery")).Json.GetProperty("text").GetString());
        Assert.Empty(Directory.GetFiles(host.Requests));
    }

    private async Task<HttpResponseMessage> PostGitHubAsync(string eventName, string json, string secret = GitHubSecret)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var signature = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/github/webhook") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-GitHub-Event", eventName);
        request.Headers.Add("X-Hub-Signature-256", signature);
        return await client.SendAsync(request, Token);
    }

    /// <summary>Writes the result of the request as ops-runner does.</summary>
    private async Task FinishAsync(string request, int code, string log)
    {
        var id = Path.GetFileNameWithoutExtension(request);
        File.Delete(request);
        await File.WriteAllTextAsync(Path.Combine(host.Results, id + ".log"), log, Token);
        await File.WriteAllTextAsync(Path.Combine(host.Results, id + ".done"), code + "\n", Token);
    }

    private static string ReleaseJson(string tag, string action = "published", bool draft = false, string repository = GitHubRepository) =>
        $$"""
        {
          "action": "{{action}}",
          "release": {
            "tag_name": "{{tag}}",
            "target_commitish": "0123456789abcdef0123456789abcdef01234567",
            "draft": {{(draft ? "true" : "false")}},
            "body": "Commit 0123456789abcdef0123456789abcdef01234567.\n\nChanges since v1.0.0.12:\n- 🇺🇦 Перша зміна 🇬🇧 First change\n- 🇺🇦 Друга зміна 🇬🇧 Second change"
          },
          "repository": { "full_name": "{{repository}}" }
        }
        """;

    /// <summary>The texts of the buttons: "keyboard" is the menu under the input field, "inline_keyboard" the buttons of a message.</summary>
    private static string[] Buttons(Call call, string kind) =>
    [
        .. call.Json.GetProperty("reply_markup").GetProperty(kind).EnumerateArray()
            .SelectMany(row => row.EnumerateArray())
            .Select(button => button.GetProperty("text").GetString()!),
    ];

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }

    private async Task SendAsync(string update)
    {
        using var content = new StringContent(update, Encoding.UTF8, "application/json");
        content.Headers.Add("X-Telegram-Bot-Api-Secret-Token", Secret);
        var response = await client.PostAsync("/telegram/webhook", content, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static int updateId;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string User(long id, string language) =>
        $"{{\"id\":{id},\"is_bot\":false,\"first_name\":\"U\",\"language_code\":\"{language}\"}}";

    private static string Message(long from, string text, string language = "uk") =>
        $"{{\"update_id\":{Interlocked.Increment(ref updateId)},\"message\":{{\"message_id\":5,\"date\":1792563600,"
        + $"\"chat\":{{\"id\":{from},\"type\":\"private\"}},\"from\":{User(from, language)},\"text\":\"{text}\"}}}}";

    private static string Callback(long from, string data, string language = "uk") =>
        $"{{\"update_id\":{Interlocked.Increment(ref updateId)},\"callback_query\":{{\"id\":\"q{updateId}\",\"from\":{User(from, language)},"
        + $"\"chat_instance\":\"1\",\"data\":\"{data}\",\"message\":{{\"message_id\":7,\"date\":1792563600,"
        + $"\"chat\":{{\"id\":{from},\"type\":\"private\"}},\"text\":\"card\"}}}}}}";

    /// <summary>The Bot API: it keeps the calls and gives the minimal correct answers.</summary>
    private sealed class FakeTelegram : HttpMessageHandler
    {
        private readonly ConcurrentQueue<Call> calls = new();

        public int Count(string method) => calls.Count(c => c.Method == method);

        public async Task<Call> WaitAsync(string method)
        {
            for (var i = 0; i < 100; i++)
            {
                var found = calls.FirstOrDefault(c => c.Method == method && !c.Taken);
                if (found is not null)
                {
                    found.Taken = true;
                    return found;
                }

                await Task.Delay(100, TestContext.Current.CancellationToken);
            }

            throw new TimeoutException($"No call of {method}. Calls: {string.Join(", ", calls.Select(c => c.Method))}");
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var method = request.RequestUri!.Segments[^1];
            var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
            calls.Enqueue(new Call(method, body));
            var result = method is "sendMessage" or "editMessageText"
                ? "{\"message_id\":9,\"date\":1792563600,\"chat\":{\"id\":1,\"type\":\"private\"},\"text\":\"x\"}"
                : "true";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"ok\":true,\"result\":{result}}}", Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class Call(string method, string body)
    {
        public string Method { get; } = method;

        public string Body { get; } = body;

        public JsonElement Json { get; } = JsonDocument.Parse(body).RootElement;

        public string Text => Json.TryGetProperty("text", out var text) ? text.GetString()! : "";

        public bool Taken { get; set; }
    }

    /// <summary>Keeps the starts of the proxy check instead of a check in the background.</summary>
    private sealed class FakeProxyCheck : IProxyCheck
    {
        public List<(long ChatId, int MessageId, Language Language)> Starts { get; } = [];

        public bool IsRunning { get; set; }

        public bool TryStart(long chatId, int messageId, Language language)
        {
            if (IsRunning)
            {
                return false;
            }

            Starts.Add((chatId, messageId, language));
            return true;
        }
    }

    private sealed class FakeHostStats : IHostStats
    {
        public TimeSpan ServerUptime() => new(12, 3, 0, 0);

        public TimeSpan BotUptime() => new(2, 5, 0);

        public IReadOnlyList<DiskUsage> Disks() =>
        [
            new("/opt", (long)(23.4 * 1024 * 1024 * 1024), 50L * 1024 * 1024 * 1024),
            new("/", 512, 2048),
        ];
    }

    private sealed class FakeSystem : ISystemCommands
    {
        public Task<string?> RunAsync(string file, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(file == "systemctl"
                ? "LoadState=loaded\nActiveState=active\nSubState=running\nActiveEnterTimestamp=@1792563600\nNRestarts=0\n"
                : "2026-10-21T10:00:00+0300 host demo[1]: started");
    }

    private sealed class FakeHealth(string version) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"status\":\"ok\",\"version\":\"{version}\"}}"),
            });
    }
}
