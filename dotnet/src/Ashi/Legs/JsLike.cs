using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ashi.Legs;

/// <summary>
/// JS と同じ振る舞いの小さな部品 (guard 組で使う)。頭の答え (unknown) の型の見分け・文字の切り出し・
/// 数の書き方・空白・単語の境目を、Bun 版と 1 字も違わないように揃える
/// </summary>
internal static partial class JsLike
{
    // ---- 頭の答え (unknown) の見分け

    /// <summary>typeof v === "number" なら値 (NaN・Infinity も含む)</summary>
    public static double? Num(JsonNode? v)
    {
        if (v is not JsonValue jv || jv.GetValueKind() != JsonValueKind.Number) return null;
        if (jv.TryGetValue<double>(out var d)) return d;
        if (jv.TryGetValue<int>(out var i)) return i;
        if (jv.TryGetValue<long>(out var l)) return l;
        if (jv.TryGetValue<float>(out var f)) return f;
        if (jv.TryGetValue<decimal>(out var m)) return (double)m;
        if (jv.TryGetValue<JsonElement>(out var el)) return el.GetDouble();
        return null;
    }

    /// <summary>typeof v === "number" &amp;&amp; Number.isFinite(v)</summary>
    public static double? FiniteNum(JsonNode? v) => Num(v) is { } d && double.IsFinite(d) ? d : null;

    /// <summary>typeof v === "string" なら値</summary>
    public static string? Str(JsonNode? v) =>
        v is JsonValue jv && jv.GetValueKind() == JsonValueKind.String ? jv.GetValue<string>() : null;

    /// <summary>JS の真偽 (Boolean(v))</summary>
    public static bool Truthy(JsonNode? v) => v switch
    {
        null => false,
        JsonObject or JsonArray => true,
        JsonValue jv => jv.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => Num(jv) is { } d && d != 0 && !double.IsNaN(d),
            JsonValueKind.String => jv.GetValue<string>() != "",
            _ => false,
        },
        _ => false,
    };

    /// <summary>String(v ?? "")</summary>
    public static string String(JsonNode? v) => v switch
    {
        null => "",
        JsonObject => "[object Object]",
        JsonArray a => string.Join(",", a.Select(x => x is null ? "" : String(x))),
        JsonValue jv => jv.GetValueKind() switch
        {
            JsonValueKind.String => jv.GetValue<string>(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => Number(Num(jv) ?? 0),
            _ => "",
        },
        _ => "",
    };

    /// <summary>Array.isArray(v) ? v : []</summary>
    public static IReadOnlyList<JsonNode?> Arr(JsonNode? v) => v is JsonArray a ? [.. a] : [];

    /// <summary>Array.isArray(v) ? v : [v]</summary>
    public static IReadOnlyList<JsonNode?> ArrOrOne(JsonNode? v) => v is JsonArray a ? [.. a] : [v];

    /// <summary>x?.key (x がオブジェクトでなければ undefined)</summary>
    public static JsonNode? Get(JsonNode? x, string key) => x is JsonObject o ? o[key] : null;

    // ---- 文字

    /// <summary>String.prototype.slice(start, end)。範囲の外は丸める (負の数は後ろから)</summary>
    public static string Slice(string s, int start, int? end = null)
    {
        var len = s.Length;
        var a = start < 0 ? Math.Max(0, len + start) : Math.Min(start, len);
        var e = end is not { } en ? len : en < 0 ? Math.Max(0, len + en) : Math.Min(en, len);
        return e <= a ? "" : s[a..e];
    }

    /// <summary>Array.prototype.slice(start)。負の数は後ろから</summary>
    public static List<T> SliceList<T>(IReadOnlyList<T> xs, int start, int? end = null)
    {
        var len = xs.Count;
        var a = start < 0 ? Math.Max(0, len + start) : Math.Min(start, len);
        var e = end is not { } en ? len : en < 0 ? Math.Max(0, len + en) : Math.Min(en, len);
        var output = new List<T>();
        for (var i = a; i < e; i++) output.Add(xs[i]);
        return output;
    }

    /// <summary>JS の空白 (WhiteSpace と LineTerminator)。C# の char.IsWhiteSpace とは \x85 と \uFEFF が違う</summary>
    public static bool IsSpace(char c) => c switch
    {
        '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00a0' or '\u1680' or '\u2028' or '\u2029'
            or '\u202f' or '\u205f' or '\u3000' or '\ufeff' => true,
        >= '\u2000' and <= '\u200a' => true,
        _ => false,
    };

    /// <summary>String.prototype.trim</summary>
    public static string Trim(string s)
    {
        var a = 0;
        var e = s.Length;
        while (a < e && IsSpace(s[a])) a++;
        while (e > a && IsSpace(s[e - 1])) e--;
        return s[a..e];
    }

    /// <summary>正規表現の JS の \s (C# の \s とは範囲が違う)</summary>
    public const string Ws = @"[\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff]";

    /// <summary>正規表現の JS の \b (u フラグ無し: 単語の字は [A-Za-z0-9_] だけ)</summary>
    public const string B = "(?:(?<=[A-Za-z0-9_])(?![A-Za-z0-9_])|(?<![A-Za-z0-9_])(?=[A-Za-z0-9_]))";

    /// <summary>s.split(w).length - 1 (重ならない出現の数)</summary>
    public static int CountOf(string s, string w)
    {
        if (w.Length == 0) return s.Length;
        var n = 0;
        for (var i = s.IndexOf(w, StringComparison.Ordinal); i >= 0; i = s.IndexOf(w, i + w.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    /// <summary>
    /// String.prototype.normalize("NFKC")。InvariantGlobalization では string.Normalize が何もしないので、
    /// そのときは全角の英数記号・和字間隔・半角カナだけを手で畳む (足りない分は取りまとめ役に報告)
    /// </summary>
    public static string Nfkc(string s)
    {
        var n = s.Normalize(NormalizationForm.FormKC);
        if (!ReferenceEquals(n, s) && n != s) return n;
        return NfkcFallback(s);
    }

    private const string HalfKana = "｡｢｣､･ｦｧｨｩｪｫｬｭｮｯｰｱｲｳｴｵｶｷｸｹｺｻｼｽｾｿﾀﾁﾂﾃﾄﾅﾆﾇﾈﾉﾊﾋﾌﾍﾎﾏﾐﾑﾒﾓﾔﾕﾖﾗﾘﾙﾚﾛﾜﾝ";
    private const string FullKana = "。「」、・ヲァィゥェォャュョッーアイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワン";
    private const string Dakuten = "カキクケコサシスセソタチツテトハヒフヘホウ";
    private const string DakutenTo = "ガギグゲゴザジズゼゾダヂヅデドバビブベボヴ";
    private const string Handakuten = "ハヒフヘホ";
    private const string HandakutenTo = "パピプペポ";

    private static string NfkcFallback(string s)
    {
        StringBuilder? sb = null;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            string? to = null;
            if (c is >= '\uff01' and <= '\uff5e') to = ((char)(c - 0xfee0)).ToString();
            else if (c == '\u3000') to = " ";
            else if (c == '\uff9e' || c == '\uff9f')
            {
                // 前の字に付く濁点・半濁点
                if (sb is not null && sb.Length > 0)
                {
                    var prev = sb[^1];
                    var k = c == '\uff9e' ? Dakuten.IndexOf(prev) : Handakuten.IndexOf(prev);
                    if (k >= 0)
                    {
                        sb[^1] = c == '\uff9e' ? DakutenTo[k] : HandakutenTo[k];
                        continue;
                    }
                }
                to = c == '\uff9e' ? "\u3099" : "\u309a";
            }
            else if (HalfKana.IndexOf(c) is var j and >= 0) to = FullKana[j].ToString();
            if (to is null)
            {
                sb?.Append(c);
                continue;
            }
            sb ??= new StringBuilder(s, 0, i, s.Length);
            sb.Append(to);
        }
        return sb?.ToString() ?? s;
    }

    /// <summary>toLowerCase</summary>
    public static string Lower(string s) => s.ToLowerInvariant();

    /// <summary>a &lt; b (文字列。UTF-16 の単位で比べる)</summary>
    public static bool Lt(string? a, string? b) => string.CompareOrdinal(a, b) < 0;

    /// <summary>a &gt; b (文字列)</summary>
    public static bool Gt(string? a, string? b) => string.CompareOrdinal(a, b) > 0;

    // ---- 数

    /// <summary>Math.round (0.5 は上へ)</summary>
    public static double Round(double v) => Math.Floor(v + 0.5);

    /// <summary>
    /// Number.prototype.toFixed。値そのもの (2 進の正確な値) で丸め、ちょうど半分なら大きいほうへ。
    /// C# の "F" は半分を偶数へ寄せる
    /// </summary>
    public static string Fixed(double x, int digits)
    {
        if (double.IsNaN(x)) return "NaN";
        if (Math.Abs(x) >= 1e21 || double.IsInfinity(x)) return Number(x);
        var neg = x < 0;
        var a = Math.Abs(x);
        var bits = BitConverter.DoubleToInt64Bits(a);
        var exp = (int)((bits >> 52) & 0x7ff);
        var frac = bits & 0xfffffffffffffL;
        BigInteger mant = exp == 0 ? frac : frac | (1L << 52);
        var e2 = exp == 0 ? -1074 : exp - 1075;
        var num = mant * BigInteger.Pow(10, digits);
        BigInteger q;
        if (e2 >= 0) q = num << e2;
        else
        {
            var den = BigInteger.One << -e2;
            q = BigInteger.DivRem(num, den, out var r);
            if (r * 2 >= den) q += 1;
        }
        var s = q.ToString(CultureInfo.InvariantCulture);
        if (digits > 0)
        {
            if (s.Length <= digits) s = new string('0', digits - s.Length + 1) + s;
            s = s[..^digits] + "." + s[^digits..];
        }
        return (neg ? "-" : "") + s;
    }

    /// <summary>Number.prototype.toString() (String(n)・テンプレートに埋めた数)</summary>
    public static string Number(double x)
    {
        if (double.IsNaN(x)) return "NaN";
        if (double.IsPositiveInfinity(x)) return "Infinity";
        if (double.IsNegativeInfinity(x)) return "-Infinity";
        if (x == 0) return "0";
        var r = x.ToString("R", CultureInfo.InvariantCulture);
        var neg = r.StartsWith('-');
        if (neg) r = r[1..];
        // 数字の並び (digits) と小数点の位置 (n: 値 = 0.digits × 10^n)
        var ePos = r.IndexOf('E', StringComparison.Ordinal);
        var mant = ePos < 0 ? r : r[..ePos];
        var e10 = ePos < 0 ? 0 : int.Parse(r[(ePos + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var dot = mant.IndexOf('.', StringComparison.Ordinal);
        var intPart = dot < 0 ? mant : mant[..dot];
        var fracPart = dot < 0 ? "" : mant[(dot + 1)..];
        var digitsAll = intPart + fracPart;
        var n = intPart.Length + e10;
        var lead = 0;
        while (lead < digitsAll.Length - 1 && digitsAll[lead] == '0') { lead++; n--; }
        var d = digitsAll[lead..].TrimEnd('0');
        if (d == "") d = "0";
        var k = d.Length;
        string output;
        if (k <= n && n <= 21) output = d + new string('0', n - k);
        else if (0 < n && n <= 21) output = d[..n] + "." + d[n..];
        else if (-6 < n && n <= 0) output = "0." + new string('0', -n) + d;
        else
        {
            var e = n - 1;
            var es = (e >= 0 ? "+" : "-") + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
            output = (k == 1 ? d : d[..1] + "." + d[1..]) + "e" + es;
        }
        return (neg ? "-" : "") + output;
    }

    /// <summary>Date.parse(iso)。読めなければ NaN</summary>
    public static double DateParse(string? iso) => Ashi.Core.Time.Ms(iso);

    // ---- 正規表現 (JS と同じ範囲に揃えたもの)

    /// <summary>/\s+/g</summary>
    [GeneratedRegex(Ws + "+")]
    public static partial Regex Spaces();

    /// <summary>/\b[0-9a-f]{8}\b/g</summary>
    [GeneratedRegex("(?<![A-Za-z0-9_])[0-9a-f]{8}(?![A-Za-z0-9_])")]
    public static partial Regex HexId();
}
