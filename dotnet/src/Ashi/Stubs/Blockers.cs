using Ashi.Core;

namespace Ashi.Legs;

// 仮のもの (guard 組の legs/blockers.ts 待ち)。束ねるときに消して本物に差し替える。
// 全部の画面の上に件数を出す (layout) ので、この 2 つだけは TS と同じ中身にしてある
public static partial class Blockers
{
    public static bool IsOpen(BlockerRecord b) => string.IsNullOrEmpty(b.ResolvedAt);

    public static List<BlockerRecord> OpenBlockers(Store store) =>
        store.Blockers().Values.Where(IsOpen).OrderByDescending(b => b.LastAt, StringComparer.Ordinal).ToList();
}
