using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ashi.Legs;

/// <summary>x 組 (x・converse・post-now・stranger・chat) で使う、JS の振る舞いに合わせた小さな道具</summary>
internal static class XShared
{
    /// <summary>JS の \s・trim が空白とみなす文字 (C# の char.IsWhiteSpace とは U+0085・U+FEFF が違う)</summary>
    public static bool IsJsSpace(char c) => c switch
    {
        '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00a0' or '\u1680' or '\u2028' or '\u2029'
            or '\u202f' or '\u205f' or '\u3000' or '\ufeff' => true,
        >= '\u2000' and <= '\u200a' => true,
        _ => false,
    };

    /// <summary>正規表現に埋める JS の \s</summary>
    public const string JsSpaceClass = @"\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff";

    /// <summary>String.prototype.trim</summary>
    public static string Trim(string s)
    {
        var a = 0;
        var b = s.Length;
        while (a < b && IsJsSpace(s[a])) a++;
        while (b > a && IsJsSpace(s[b - 1])) b--;
        return s[a..b];
    }

    /// <summary>String.prototype.slice (範囲外は丸める・負は後ろから)</summary>
    public static string Slice(string s, int start, int? end = null)
    {
        var n = s.Length;
        var a = start < 0 ? Math.Max(0, n + start) : Math.Min(start, n);
        var e = end ?? n;
        var b = e < 0 ? Math.Max(0, n + e) : Math.Min(e, n);
        return b <= a ? "" : s[a..b];
    }

    /// <summary>JSON の文字列ならその値 (typeof v === "string")</summary>
    public static string? Str(JsonNode? v) =>
        v is JsonValue jv && jv.GetValueKind() == JsonValueKind.String ? jv.GetValue<string>() : null;

    /// <summary>String(v)。無い値 (undefined) は "undefined"</summary>
    public static string JsString(JsonNode? v) => v switch
    {
        null => "undefined",
        JsonValue jv when jv.GetValueKind() == JsonValueKind.String => jv.GetValue<string>(),
        JsonValue jv when jv.GetValueKind() == JsonValueKind.Number => JsNumber(jv.GetValue<double>()),
        JsonValue jv when jv.GetValueKind() == JsonValueKind.True => "true",
        JsonValue jv when jv.GetValueKind() == JsonValueKind.False => "false",
        JsonValue => "null",
        JsonArray a => string.Join(",", a.Select(x => x is null ? "" : JsString(x))),
        _ => "[object Object]",
    };

    /// <summary>String(v ?? fallback)</summary>
    public static string JsStringOr(JsonNode? v, string fallback) =>
        v is null || (v is JsonValue jv && jv.GetValueKind() == JsonValueKind.Null) ? fallback : JsString(v);

    private static string JsNumber(double d) =>
        double.IsNaN(d) ? "NaN" : double.IsInfinity(d) ? (d > 0 ? "Infinity" : "-Infinity") : d.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>JSON の数 (typeof v === "number")</summary>
    public static double? Num(JsonNode? v) =>
        v is JsonValue jv && jv.GetValueKind() == JsonValueKind.Number ? jv.GetValue<double>() : null;

    /// <summary>v === true</summary>
    public static bool IsTrue(JsonNode? v) => v is JsonValue jv && jv.GetValueKind() == JsonValueKind.True;

    /// <summary>v === false</summary>
    public static bool IsFalse(JsonNode? v) => v is JsonValue jv && jv.GetValueKind() == JsonValueKind.False;

    /// <summary>JS の真偽 (truthy)</summary>
    public static bool Truthy(JsonNode? v) => v switch
    {
        null => false,
        JsonValue jv => jv.GetValueKind() switch
        {
            JsonValueKind.String => jv.GetValue<string>() != "",
            JsonValueKind.Number => jv.GetValue<double>() is var d && d != 0 && !double.IsNaN(d),
            JsonValueKind.True => true,
            _ => false,
        },
        _ => true,
    };

    /// <summary>Array.isArray(v) ? v : []</summary>
    public static List<JsonNode?> Arr(JsonNode? v) => v is JsonArray a ? [.. a] : [];

    /// <summary>文字だけの配列を JSON に (ログ用)</summary>
    public static JsonArray JArr(IEnumerable<string> xs) => new([.. xs.Select(x => (JsonNode?)JsonValue.Create(x))]);

    /// <summary>
    /// 頭の new_questions (unknown) を RawQuestion の並びに。track を渡せば上書きする (`{ ...q, track }`)。
    /// 配列でなければ空
    /// </summary>
    public static List<RawQuestion> RawQuestions(JsonNode? v, string? track = null) =>
        Arr(v).Select(n =>
        {
            var o = n as JsonObject;
            return new RawQuestion
            {
                Text = o?["text"]?.DeepClone(),
                Theme = o?["theme"]?.DeepClone(),
                Interest = o?["interest"]?.DeepClone(),
                Importance = o?["importance"]?.DeepClone(),
                Feasibility = o?["feasibility"]?.DeepClone(),
                Track = track is not null ? JsonValue.Create(track) : o?["track"]?.DeepClone(),
            };
        }).ToList();

    /// <summary>new URLSearchParams(pairs).toString() (application/x-www-form-urlencoded)</summary>
    public static string FormEncode(IEnumerable<KeyValuePair<string, string>> pairs) =>
        string.Join("&", pairs.Select(p => FormEncode(p.Key) + "=" + FormEncode(p.Value)));

    private static string FormEncode(string s)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            var c = (char)b;
            if (c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '*' or '-' or '.' or '_')
                sb.Append(c);
            else if (c == ' ')
                sb.Append('+');
            else
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>process.env の代わり</summary>
    public static Func<string, string?> Env(Func<string, string?>? env) => env ?? Environment.GetEnvironmentVariable;
}
