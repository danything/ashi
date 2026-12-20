using Ashi.Core;

namespace Ashi.Legs;

// 仮のもの (x 組の legs/chat.ts 待ち)
public sealed class ChatRefusedException(string message) : Exception(message);

public sealed record ChatContext
{
    public required Store Store { get; init; }
    public required IHead Head { get; init; }
    public required IReadOnlyList<Tool> Tools { get; init; }
    public Func<DateTimeOffset>? Now { get; init; }
    public Func<string, Task>? Notify { get; init; }
}

public sealed record ChatResult(string Reply, List<string> Added, List<string> Crawl, double Usd);

public sealed record ChatThinking(string Question, string At);

public static partial class Chat
{
    public static ChatThinking? ChatInFlight(string by) => throw new NotImplementedException("chat 待ち");

    public static Task<ChatResult> Talk(ChatContext ctx, string by, IReadOnlyList<Turn> history, string message) => throw new NotImplementedException("chat 待ち");
}
