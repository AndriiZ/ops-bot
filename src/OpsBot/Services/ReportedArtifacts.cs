using Microsoft.Extensions.Options;

namespace OpsBot.Services;

/// <summary>
/// The artifacts that the bot already told the administrators about (data/state/reported-artifacts, one "service version" in a line).
/// <see cref="Chat.ServiceMonitor"/> and <see cref="Chat.ResultWatcher"/> use it, thus one artifact gives one message.
/// </summary>
internal sealed class ReportedArtifacts(IOptions<OpsOptions> options)
{
    private readonly Lock gate = new();

    private string FilePath => Path.Combine(options.Value.StateDirectory, "reported-artifacts");

    /// <summary>Marks the artifact as reported. Returns <c>false</c> if the bot reported it before.</summary>
    public bool TryAdd(string service, string version)
    {
        lock (gate)
        {
            var key = $"{service} {version}";
            var lines = File.Exists(FilePath) ? File.ReadAllLines(FilePath).ToList() : [];
            if (lines.Contains(key))
            {
                return false;
            }

            lines.Add(key);
            Directory.CreateDirectory(options.Value.StateDirectory);
            // The last 500 lines are enough: deploy.sh removes the old artifacts.
            File.WriteAllLines(FilePath, lines.TakeLast(500));
            return true;
        }
    }
}
