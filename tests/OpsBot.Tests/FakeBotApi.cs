using System.Net;
using System.Text;
using System.Text.Json;

namespace OpsBot.Tests;

/// <summary>A Bot API that keeps the messages (<c>sendMessage</c>) and gives the minimal correct answers.</summary>
internal sealed class FakeBotApi : HttpMessageHandler
{
    private readonly List<(long ChatId, string Text)> sent = [];

    public IReadOnlyList<(long ChatId, string Text)> SentTo(long chatId)
    {
        lock (sent)
        {
            return [.. sent.Where(m => m.ChatId == chatId)];
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var method = request.RequestUri!.Segments[^1];
        var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
        if (method == "sendMessage")
        {
            using var json = JsonDocument.Parse(body);
            lock (sent)
            {
                sent.Add((json.RootElement.GetProperty("chat_id").GetInt64(), json.RootElement.GetProperty("text").GetString()!));
            }
        }

        var result = method is "sendMessage" or "editMessageText"
            ? "{\"message_id\":9,\"date\":1792563600,\"chat\":{\"id\":1,\"type\":\"private\"},\"text\":\"x\"}"
            : "true";
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"{{\"ok\":true,\"result\":{result}}}", Encoding.UTF8, "application/json"),
        };
    }
}
