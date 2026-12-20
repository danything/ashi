using System.Text.Json.Nodes;

namespace Ashi.Legs;

// 仮のもの (取りまとめ役の legs/walk.ts 待ち)。名前と引数の形だけ。束ねるときに消す。
// 注意: Ashi.Core.Walk (状態の型) と名前がぶつかる
public static partial class Walk
{
    public static List<string> CrawlIds(JsonNode? v) => throw new NotImplementedException();
}
