using System.Text.Json;
using Microsoft.Extensions.Options;

namespace OpsBot.Chat;

/// <summary>
/// The version of the command buttons (<see cref="CommandMenu.Version"/>) that each administrator got. When the buttons change,
/// the bot sends the new buttons once. The file keeps the versions.
/// </summary>
internal sealed class MenuVersions(IOptions<OpsOptions> options)
{
    private readonly Lock gate = new();
    private Dictionary<long, int>? versions;

    private string FilePath => Path.Combine(options.Value.StateDirectory, "menu-versions.json");

    public int Get(long userId)
    {
        lock (gate)
        {
            return Load().GetValueOrDefault(userId);
        }
    }

    public void Set(long userId, int version)
    {
        lock (gate)
        {
            var all = Load();
            all[userId] = version;
            Save(all);
        }
    }

    private Dictionary<long, int> Load()
    {
        if (versions is not null)
        {
            return versions;
        }

        try
        {
            versions = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Dictionary<long, int>>(File.ReadAllText(FilePath)) ?? []
                : [];
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            versions = [];
        }

        return versions;
    }

    private void Save(Dictionary<long, int> all)
    {
        try
        {
            Directory.CreateDirectory(options.Value.StateDirectory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(all));
        }
        catch (IOException)
        {
            // The version stays in the memory until a restart.
        }
    }
}
