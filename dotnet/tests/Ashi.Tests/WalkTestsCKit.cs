using System.Globalization;
using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>proposals-1110-b・1110-c・1111 の walk を通すテストの下回り</summary>
internal static class WalkTestsCKit
{
    /// <summary>new Date("…") (オフセットが無ければローカル時刻)</summary>
    public static DateTimeOffset Date(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>ローカル時刻の ISO (new Date(local).toISOString())</summary>
    public static string At(string local) => Time.Iso(Date(local));

    /// <summary>step を 1 歩</summary>
    public static Task<StepOutcome> Step(Store store, IHead head, DateTimeOffset now, double rng) =>
        Walking.Step(new WalkLegs { Store = store, Head = head, Tools = [], Now = () => now, Rng = () => rng });

    /// <summary>base に over の項目を上書きした JsonObject</summary>
    public static JsonObject With(JsonObject b, JsonObject? over)
    {
        if (over is not null)
            foreach (var (k, v) in over.ToList()) b[k] = v?.DeepClone();
        return b;
    }

    /// <summary>JSON の深い比べ (toEqual)</summary>
    public static void JsonEqual(string expected, JsonNode? actual) =>
        Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(expected), actual),
            $"expected {expected} but got {Json.Stringify(actual)}");

    /// <summary>toMatchObject (オブジェクトは部分、配列は長さも)</summary>
    public static void Match(string expected, JsonNode? actual) =>
        Assert.IsTrue(Sub(JsonNode.Parse(expected), actual), $"expected {expected} ⊂ {Json.Stringify(actual)}");

    public static void Match(string expected, Question? q) => Match(expected, q is null ? null : Json.Node(q, Json.Pretty.Question));

    public static void Match(string expected, IEnumerable<OwnerCorrection>? xs) =>
        Match(expected, xs is null ? null : new JsonArray([.. xs.Select(x => Json.Node(x, Json.Pretty.OwnerCorrection))]));

    private static bool Sub(JsonNode? e, JsonNode? a) => e switch
    {
        JsonObject eo => a is JsonObject ao && eo.All(kv => ao.TryGetPropertyValue(kv.Key, out var av) ? Sub(kv.Value, av) : kv.Value is null),
        JsonArray ea => a is JsonArray aa && ea.Count == aa.Count && ea.Select((x, i) => Sub(x, aa[i])).All(b => b),
        JsonValue ev when ev.GetValueKind() == System.Text.Json.JsonValueKind.Number =>
            a is JsonValue av2 && av2.GetValueKind() == System.Text.Json.JsonValueKind.Number && ev.GetValue<double>() == av2.GetValue<double>(),
        _ => JsonNode.DeepEquals(e, a),
    };

    /// <summary>最近のログから event の 1 件</summary>
    public static LogEntry? LogOf(Store store, string ev) => store.RecentLog(10).FirstOrDefault(e => e.Event == ev);

    /// <summary>文字の組が重ならない文 (近い重複としてはじかれないように)</summary>
    public static string Distinct(int i) =>
        string.Concat(Enumerable.Range(0, 12).Select(k => char.ConvertFromUtf32(0x4e00 + i * 50 + k)));
}
