using Telegram.Bot.Types.ReplyMarkups;

namespace OpsBot.Chat;

/// <summary>
/// The command buttons under the input field. The bot shows them after /start: the main commands and «Інші команди».
/// A button sends its text; the handler finds the command by the text in the language of the administrator or in the other language.
/// The handler examines the rights again: a button text typed by a user gives no more rights than the command.
/// </summary>
internal static class CommandMenu
{
    /// <summary>The internal name of the button «Інші команди».</summary>
    public const string MoreCommand = "more";

    /// <summary>Increase it at each change of the buttons. The bot then sends the new buttons to each administrator once.</summary>
    public const int Version = 2;

    private static readonly MenuItem[] Main =
    [
        new("status", t => t.MenuStatus),
        new("stats", t => t.MenuStats),
        new("proxy", t => t.MenuProxy),
        new("help", t => t.MenuHelp),
    ];

    private static readonly MenuItem[] More =
    [
        new("lang", t => t.OtherLanguage),
    ];

    private static readonly Dictionary<string, string> ByText = new[] { Texts.Uk, Texts.En }
        .SelectMany(t => Main.Select(i => (Label: i.Label(t), i.Command)).Append((Label: t.MoreButton, Command: MoreCommand)))
        .DistinctBy(x => x.Label)
        .ToDictionary(x => x.Label, x => x.Command, StringComparer.Ordinal);

    /// <summary>Rows of two buttons: the main commands and «Інші команди».</summary>
    public static ReplyKeyboardMarkup Keyboard(Texts t)
    {
        var labels = Main.Select(i => i.Label(t)).Append(t.MoreButton).ToArray();
        return new ReplyKeyboardMarkup(labels.Chunk(2).Select(row => row.Select(l => new KeyboardButton(l)).ToArray()))
        {
            ResizeKeyboard = true,
            IsPersistent = true,
        };
    }

    /// <summary>The other commands as buttons <c>cmd:&lt;command&gt;</c>.</summary>
    public static InlineKeyboardMarkup MoreKeyboard(Texts t) => new(
        More
            .Select(i => InlineKeyboardButton.WithCallbackData(i.Label(t), $"cmd:{i.Command}"))
            .Chunk(2)
            .Select(row => row.ToArray()));

    /// <summary>The command of a menu button text (or <see cref="MoreCommand"/>).</summary>
    public static bool TryGetCommand(string? text, out string command)
    {
        command = "";
        return text is not null && ByText.TryGetValue(text.Trim(), out command!);
    }

    /// <summary>The button <c>cmd:…</c> must be in the list «Інші команди».</summary>
    public static bool IsMoreCommand(string command) => More.Any(i => i.Command == command);

    private sealed record MenuItem(string Command, Func<Texts, string> Label);
}
