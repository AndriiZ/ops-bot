namespace OpsBot.Services;

/// <summary>
/// The changes of a build from the GitHub release description. The workflow (.github/workflows/build.yml) writes them so:
/// a line «Changes since v1.0.0.6:» (or «Changes:» for the first release) and after it one change in each line «- …»:
/// «🇺🇦 &lt;Change-uk&gt; 🇬🇧 &lt;Change-en&gt;» from CHANGES.json. A line without the flags gives the same text in both languages.
/// </summary>
internal sealed record ReleaseNotes(string? Since, IReadOnlyList<Change> Changes, int Omitted)
{
    public const int MaxChanges = 30;

    /// <summary>A line has the Ukrainian and the English text of the change.</summary>
    public const int MaxChangeLength = 800;

    private const string Header = "Changes";
    private const string SincePrefix = "Changes since ";
    private const string UkFlag = "🇺🇦 ";
    private const string EnFlag = "🇬🇧 ";

    /// <summary>The tag of a release: «v» and the version, for example v1.0.0.845.</summary>
    public static bool IsReleaseTag(string? tag) => tag is { Length: > 1 } && tag[0] == 'v' && ReleaseVersion.IsValid(tag[1..]);

    /// <summary>Null: the description has no list of changes.</summary>
    public static ReleaseNotes? Parse(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        string? since = null;
        var inList = false;
        var changes = new List<Change>();
        var omitted = 0;
        foreach (var raw in body.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (!inList)
            {
                if (line.StartsWith(Header, StringComparison.Ordinal) && line.EndsWith(':'))
                {
                    inList = true;
                    if (line.StartsWith(SincePrefix, StringComparison.Ordinal) && IsReleaseTag(line[SincePrefix.Length..^1]))
                    {
                        since = line[SincePrefix.Length..^1];
                    }
                }

                continue;
            }

            if (!line.StartsWith("- ", StringComparison.Ordinal))
            {
                continue;
            }

            var text = line[2..].Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (changes.Count == MaxChanges)
            {
                omitted++;
                continue;
            }

            changes.Add(ParseChange(text.Length > MaxChangeLength ? text[..(MaxChangeLength - 1)] + "…" : text));
        }

        return inList ? new ReleaseNotes(since, changes, omitted) : null;
    }

    /// <summary>«🇺🇦 uk 🇬🇧 en», «🇺🇦 uk», «🇬🇧 en» or a text for both languages.</summary>
    private static Change ParseChange(string text)
    {
        string uk;
        string en;
        var split = text.IndexOf(" " + EnFlag, StringComparison.Ordinal);
        if (text.StartsWith(UkFlag, StringComparison.Ordinal) && split > 0)
        {
            (uk, en) = (text[UkFlag.Length..split].Trim(), text[(split + 1 + EnFlag.Length)..].Trim());
        }
        else if (text.StartsWith(UkFlag, StringComparison.Ordinal))
        {
            uk = en = text[UkFlag.Length..].Trim();
        }
        else if (text.StartsWith(EnFlag, StringComparison.Ordinal))
        {
            uk = en = text[EnFlag.Length..].Trim();
        }
        else
        {
            uk = en = text;
        }

        return new Change(0, "", "", uk, en);
    }
}
