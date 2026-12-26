using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using OpsBot.Services;

namespace OpsBot.Chat;

/// <summary>
/// POST /github/webhook: the repository webhook for the event «Releases».
/// The endpoint examines the HMAC-SHA256 signature (X-Hub-Signature-256) of the raw body.
/// For a published release v&lt;VERSION&gt;, it announces the build to the administrators.
/// It ignores other events and other releases with status 200, thus GitHub does not send them again.
/// </summary>
internal static partial class GitHubWebhookEndpoint
{
    private const string SignatureHeader = "X-Hub-Signature-256";
    private const string EventHeader = "X-GitHub-Event";
    private const int MaxBodyBytes = 1024 * 1024;

    public static async Task<IResult> HandleAsync(
        HttpRequest request,
        IOptions<GitHubOptions> options,
        ReleaseAnnouncements announcements,
        ServiceCatalog catalog,
        ILoggerFactory loggers,
        CancellationToken cancellationToken)
    {
        var config = options.Value;
        if (config.WebhookSecret.Length == 0)
        {
            return Results.NotFound();
        }

        if (request.ContentLength > MaxBodyBytes)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var body = await ReadBodyAsync(request.Body, cancellationToken);
        if (body is null)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        if (!IsSignatureValid(request.Headers[SignatureHeader].ToString(), body, config.WebhookSecret))
        {
            return Results.Unauthorized();
        }

        var logger = loggers.CreateLogger(typeof(GitHubWebhookEndpoint));
        if (request.Headers[EventHeader].ToString() != "release")
        {
            // "ping" comes when the webhook is added. Other events are not necessary.
            return Results.Ok();
        }

        ReleaseEvent? release;
        try
        {
            release = ParseRelease(body);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (release is not { Action: "published", Draft: false } || !ReleaseNotes.IsReleaseTag(release.Tag))
        {
            return Results.Ok();
        }

        // The repositories of the services (GITHUB_REPO) are always accepted.
        if (config.Repository.Length > 0
            && !string.Equals(release.Repository, config.Repository, StringComparison.OrdinalIgnoreCase)
            && !catalog.All().Any(s => string.Equals(s.GithubRepo, release.Repository, StringComparison.OrdinalIgnoreCase)))
        {
            LogOtherRepository(logger, release.Repository);
            return Results.Ok();
        }

        if (await announcements.AnnounceAsync(release.Repository, release.Tag, release.Commit, ReleaseNotes.Parse(release.Body), cancellationToken))
        {
            LogAnnounced(logger, release.Repository, release.Tag);
        }

        return Results.Ok();
    }

    internal static bool IsSignatureValid(string header, byte[] body, string secret)
    {
        const string prefix = "sha256=";
        if (secret.Length == 0 || !header.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        byte[] received;
        try
        {
            received = Convert.FromHexString(header.AsSpan(prefix.Length));
        }
        catch (FormatException)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);
        return CryptographicOperations.FixedTimeEquals(expected, received);
    }

    private static async Task<byte[]?> ReadBodyAsync(Stream body, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static ReleaseEvent? ParseRelease(byte[] body)
    {
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        if (!root.TryGetProperty("release", out var release) || release.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var commit = Text(release, "target_commitish");
        return new ReleaseEvent(
            Text(root, "action") ?? "",
            Text(release, "tag_name") ?? "",
            release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True,
            commit is { Length: >= 12 } && commit.All(char.IsAsciiHexDigit) ? commit[..12] : null,
            root.TryGetProperty("repository", out var repository) ? Text(repository, "full_name") ?? "" : "",
            Text(release, "body"));
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed record ReleaseEvent(string Action, string Tag, bool Draft, string? Commit, string Repository, string? Body);

    [LoggerMessage(Level = LogLevel.Information, Message = "GitHub: a new release {Tag} of {Repository}, the announcement is sent")]
    private static partial void LogAnnounced(ILogger logger, string repository, string tag);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub: the event of the repository {Repository} is skipped (GitHub:Repository is another, and no service has it in GITHUB_REPO)")]
    private static partial void LogOtherRepository(ILogger logger, string repository);
}

/// <summary>Announces a new GitHub release to the administrators, each in the own language. One announcement for each release.</summary>
internal sealed class ReleaseAnnouncements(Notifier notifier, ServiceCatalog catalog, ServiceInspector inspector, IOptions<OpsOptions> options)
{
    private readonly SemaphoreSlim gate = new(1, 1);

    private string AnnouncedFile => Path.Combine(options.Value.StateDirectory, "announced-releases");

    /// <param name="repository">owner/repo.</param>
    /// <param name="tag">The tag of the release: v&lt;VERSION&gt;.</param>
    /// <param name="commit">The first 12 characters of the commit. Null: unknown.</param>
    /// <param name="notes">The changes from the release description. Null: the description has no list.</param>
    /// <returns><c>false</c> if the bot already announced this release.</returns>
    public async Task<bool> AnnounceAsync(string repository, string tag, string? commit, ReleaseNotes? notes, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var key = $"{repository} {tag}";
            var announced = File.Exists(AnnouncedFile) ? File.ReadAllLines(AnnouncedFile).ToList() : [];
            if (announced.Contains(key))
            {
                return false;
            }

            announced.Add(key);
            Directory.CreateDirectory(options.Value.StateDirectory);
            // The last 200 lines are enough: GitHub sends the same event again only after a failure.
            File.WriteAllLines(AnnouncedFile, announced.TakeLast(200));
            var updateService = await UpdateServiceAsync(repository, tag, cancellationToken);
            await notifier.BroadcastAsync(
                t => Cards.ReleaseAnnounced(t, Html.Escape(repository), Html.Escape(tag), commit, notes, updateService), cancellationToken);
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// The id of the service whose GITHUB_REPO is this repository, when the button «Оновити» makes sense:
    /// the release is newer than the active version. Else null.
    /// </summary>
    private async Task<string?> UpdateServiceAsync(string repository, string tag, CancellationToken cancellationToken)
    {
        var service = catalog.All().FirstOrDefault(s => string.Equals(s.GithubRepo, repository, StringComparison.OrdinalIgnoreCase));
        if (service is null)
        {
            return null;
        }

        var version = tag[1..];
        var state = await inspector.InspectAsync(service, cancellationToken);
        return ReleaseVersion.IsNewer(version, state.Active) ? service.Id : null;
    }
}
