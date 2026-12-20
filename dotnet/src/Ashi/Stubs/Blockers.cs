// 仮のもの (guard 組の legs/blockers.ts 待ち)。束ねるときに消して本物に差し替える
using Ashi.Core;

namespace Ashi.Legs;

public static partial class Blockers
{
    /// <summary>webhookNotify (NOTIFY_WEBHOOK_URL へ { text } を送る)</summary>
    public static Func<string, Task> WebhookNotify { get; } = _ => throw new NotImplementedException();

    /// <summary>raiseBlocker。source: head / feed / fetch / report / x。notify が null なら WebhookNotify</summary>
    public static Task<bool> RaiseBlocker(Store store, string source, Blockage b, DateTimeOffset now, Func<string, Task>? notify = null) =>
        throw new NotImplementedException();

    /// <summary>resolveBlockers (key が prefix で始まる開いたものを片づける)</summary>
    public static void ResolveBlockers(Store store, string prefix, DateTimeOffset now) => throw new NotImplementedException();

    /// <summary>feedBlockage(feed, error)</summary>
    public static Blockage FeedBlockage(Feed feed, string error) => throw new NotImplementedException();
}
