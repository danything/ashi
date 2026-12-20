using Ashi.Core;

namespace Ashi.Legs;

// 仮のもの (guard 組の legs/blockers.ts 待ち)。名前と引数の形だけ。束ねるときに消す
public static partial class Blockers
{
    public static Func<string, Task> WebhookNotify => throw new NotImplementedException();
    public static Task<bool> RaiseBlocker(Store store, string source, Blockage b, DateTimeOffset now, Func<string, Task>? notify = null) => throw new NotImplementedException();
    public static void ResolveBlockers(Store store, string prefix, DateTimeOffset now) => throw new NotImplementedException();
    public static List<BlockerRecord> OpenBlockers(Store store) => throw new NotImplementedException();
    public static string BlockersText(Store store) => throw new NotImplementedException();
}
