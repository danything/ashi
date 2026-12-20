using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Ashi.Tests;

/// <summary>
/// 本物の Claude API の代わり。受け取った要求を取っておき、用意した答え (SSE の本文か、エラー) を順に返す。
/// 答えが尽きたら最後のものを返し続ける
/// </summary>
internal sealed class FakeClaudeApi(params Func<HttpResponseMessage>[] replies) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, JsonObject Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var text = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request, (JsonObject)JsonNode.Parse(text)!));
        var reply = replies[Math.Min(Requests.Count - 1, replies.Length - 1)];
        return reply();
    }

    public HttpClient Client() => new(this);

    /// <summary>Messages API のストリームの本文を組む。text は text_delta、tool_use は input_json_delta で流す</summary>
    public static Func<HttpResponseMessage> Stream(
        string model,
        string stopReason,
        JsonArray content,
        JsonObject? usage = null,
        JsonObject? stopDetails = null,
        bool cutBeforeStop = false,
        string? errorType = null)
    {
        var sb = new StringBuilder();
        void Ev(JsonObject o) => sb.Append("event: ").Append(o["type"]!.GetValue<string>()).Append("\ndata: ").Append(o.ToJsonString()).Append("\n\n");
        var u = usage?.DeepClone().AsObject() ?? [];
        var startUsage = new JsonObject
        {
            ["input_tokens"] = u["input_tokens"]?.DeepClone() ?? 0,
            ["cache_read_input_tokens"] = u["cache_read_input_tokens"]?.DeepClone() ?? 0,
            ["cache_creation_input_tokens"] = u["cache_creation_input_tokens"]?.DeepClone() ?? 0,
            ["output_tokens"] = 1,
        };
        Ev(new JsonObject
        {
            ["type"] = "message_start",
            ["message"] = new JsonObject
            {
                ["id"] = "msg_1",
                ["type"] = "message",
                ["role"] = "assistant",
                ["model"] = model,
                ["content"] = new JsonArray(),
                ["stop_reason"] = null,
                ["usage"] = startUsage,
            },
        });
        sb.Append(": keep-alive\n\n");
        Ev(new JsonObject { ["type"] = "ping" });
        var i = 0;
        foreach (var block in content.OfType<JsonObject>())
        {
            var type = block["type"]!.GetValue<string>();
            switch (type)
            {
                case "text":
                    Ev(new JsonObject { ["type"] = "content_block_start", ["index"] = i, ["content_block"] = new JsonObject { ["type"] = "text", ["text"] = "" } });
                    var t = block["text"]!.GetValue<string>();
                    // 2 つに分けて流す
                    var half = t.Length / 2;
                    foreach (var part in new[] { t[..half], t[half..] })
                        Ev(new JsonObject { ["type"] = "content_block_delta", ["index"] = i, ["delta"] = new JsonObject { ["type"] = "text_delta", ["text"] = part } });
                    break;
                case "tool_use":
                case "server_tool_use":
                    Ev(new JsonObject
                    {
                        ["type"] = "content_block_start",
                        ["index"] = i,
                        ["content_block"] = new JsonObject { ["type"] = type, ["id"] = block["id"]!.DeepClone(), ["name"] = block["name"]!.DeepClone(), ["input"] = new JsonObject() },
                    });
                    Ev(new JsonObject
                    {
                        ["type"] = "content_block_delta",
                        ["index"] = i,
                        ["delta"] = new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = block["input"]!.ToJsonString() },
                    });
                    break;
                case "thinking":
                    Ev(new JsonObject { ["type"] = "content_block_start", ["index"] = i, ["content_block"] = new JsonObject { ["type"] = "thinking", ["thinking"] = "", ["signature"] = "" } });
                    Ev(new JsonObject { ["type"] = "content_block_delta", ["index"] = i, ["delta"] = new JsonObject { ["type"] = "signature_delta", ["signature"] = block["signature"]!.DeepClone() } });
                    break;
                default:
                    Ev(new JsonObject { ["type"] = "content_block_start", ["index"] = i, ["content_block"] = block.DeepClone() });
                    break;
            }
            Ev(new JsonObject { ["type"] = "content_block_stop", ["index"] = i });
            i++;
        }
        if (errorType is not null)
            Ev(new JsonObject { ["type"] = "error", ["error"] = new JsonObject { ["type"] = errorType, ["message"] = "Overloaded" } });
        Ev(new JsonObject
        {
            ["type"] = "message_delta",
            ["delta"] = new JsonObject { ["stop_reason"] = stopReason, ["stop_sequence"] = null, ["stop_details"] = stopDetails?.DeepClone() },
            ["usage"] = new JsonObject
            {
                ["output_tokens"] = u["output_tokens"]?.DeepClone() ?? 0,
                ["server_tool_use"] = u["server_tool_use"]?.DeepClone(),
            },
        });
        if (!cutBeforeStop) Ev(new JsonObject { ["type"] = "message_stop" });
        var body = sb.ToString();
        return () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
        };
    }

    /// <summary>エラーの答え (本文は API と同じ形)</summary>
    public static Func<HttpResponseMessage> Error(int status, string type, string message) => () =>
        new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(
                new JsonObject { ["type"] = "error", ["error"] = new JsonObject { ["type"] = type, ["message"] = message } }.ToJsonString(),
                Encoding.UTF8,
                "application/json"),
        };

    public static JsonArray Text(string text) => [new JsonObject { ["type"] = "text", ["text"] = text }];
}
