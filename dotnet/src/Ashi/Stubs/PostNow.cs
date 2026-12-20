using Ashi.Core;

namespace Ashi.Legs;

// 仮のもの (x 組の legs/post-now.ts 待ち)
public sealed class PostRefusedException(string message) : Exception(message);

public sealed record PostNowContext
{
    public required Store Store { get; init; }
    public required IHead Head { get; init; }
    public Func<DateTimeOffset>? Now { get; init; }
    public Func<string, string?>? Env { get; init; }
    public HttpClient? Http { get; init; }
}

public sealed record PostNowResult(string Text, string Id);

public static class PostNow
{
    public static Task<PostNowResult> Run(PostNowContext ctx) => throw new NotImplementedException("post-now 待ち");
}
