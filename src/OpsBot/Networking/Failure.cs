using OpsBot.Chat;

namespace OpsBot.Networking;

/// <summary>The reason of a failed check in both languages. A message of .NET is the same in both.</summary>
internal sealed record Failure(string Uk, string En)
{
    private const int MaxReasonLength = 300;

    public static Failure Same(string text) => new(text, text);

    /// <summary>The messages of the exception and its inner exceptions: «Couldn't connect … → Connection refused».</summary>
    public static Failure FromException(Exception ex)
    {
        var text = ProxyFailoverHandler.Reason(ex);
        return Same(text.Length > MaxReasonLength ? text[..MaxReasonLength] + "…" : text);
    }

    public string For(Texts t) => t.Language == Language.En ? En : Uk;
}
