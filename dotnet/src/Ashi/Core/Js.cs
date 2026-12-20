using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ashi.Core;

/// <summary>
/// JS と同じ振る舞いの小さな部品。頭の答え (unknown) の見分け・文字の切り出し・数の書き方・空白・
/// 単語の境目・URL・日付・NFKC を、Bun 版と 1 字も違わないように揃える
/// </summary>
internal static partial class Js
{
    // ---- 空白

    /// <summary>JS の正規表現の \s と同じ文字 (C# の \s とは範囲が違う)。[...] の中に入れて使う</summary>
    public const string S = @"\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff";

    /// <summary>正規表現の JS の \s</summary>
    /// <summary><see cref="S"/> と同じ (prompts・style の写しの呼び名)</summary>
    public const string Space = S;

    public const string Ws = "[" + S + "]";

    /// <summary>正規表現の JS の \b (u フラグ無し: 単語の字は [A-Za-z0-9_] だけ)</summary>
    public const string B = "(?:(?<=[A-Za-z0-9_])(?![A-Za-z0-9_])|(?<![A-Za-z0-9_])(?=[A-Za-z0-9_]))";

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

    /// <summary>/\s+/g</summary>
    [GeneratedRegex(Ws + "+")]
    public static partial Regex Spaces();

    /// <summary>/\b[0-9a-f]{8}\b/g</summary>
    [GeneratedRegex("(?<![A-Za-z0-9_])[0-9a-f]{8}(?![A-Za-z0-9_])")]
    public static partial Regex HexId();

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

    /// <summary>v === true</summary>
    public static bool IsTrue(JsonNode? v) => v is JsonValue jv && jv.GetValueKind() == JsonValueKind.True;

    /// <summary>v === false</summary>
    public static bool IsFalse(JsonNode? v) => v is JsonValue jv && jv.GetValueKind() == JsonValueKind.False;

    /// <summary>x ?? が通す値か (null でも undefined でもない)</summary>
    public static bool Has(JsonNode? n) => n is not null && !(n is JsonValue v && v.GetValueKind() == JsonValueKind.Null);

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
    public static string String(JsonNode? v) => Has(v) ? JsString(v) : "";

    /// <summary>String(v)。無い値 (undefined) は "undefined"、null は "null"</summary>
    public static string JsString(JsonNode? v) => v switch
    {
        null => "undefined",
        JsonValue jv => jv.GetValueKind() switch
        {
            JsonValueKind.String => jv.GetValue<string>(),
            JsonValueKind.Number => Number(Num(jv) ?? 0),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "null",
        },
        JsonArray a => string.Join(",", a.Select(x => Has(x) ? JsString(x) : "")),
        _ => "[object Object]",
    };

    /// <summary>String(v ?? fallback)</summary>
    public static string JsStringOr(JsonNode? v, string fallback) => Has(v) ? JsString(v) : fallback;

    /// <summary>`${x}` の x (null / undefined を含む)。missing は undefined</summary>
    public static string Tpl(JsonNode? n, bool missing = false) =>
        n is null ? (missing ? "undefined" : "null") : JsString(n);

    /// <summary>Array.isArray(v) ? v : []</summary>
    public static List<JsonNode?> Arr(JsonNode? v) => v is JsonArray a ? [.. a] : [];

    /// <summary>Array.isArray(v) ? v : [v]</summary>
    public static List<JsonNode?> ArrOrOne(JsonNode? v) => v is JsonArray a ? [.. a] : [v];

    /// <summary>x?.key (x がオブジェクトでなければ undefined)</summary>
    public static JsonNode? Get(JsonNode? x, string key) => x is JsonObject o ? o[key] : null;

    /// <summary>a?.[i]</summary>
    public static JsonNode? At(JsonNode? n, int i) => n is JsonArray a && i >= 0 && i < a.Count ? a[i] : null;

    /// <summary>文字だけの配列を JSON に (ログ用)</summary>
    public static JsonArray JArr(IEnumerable<string> xs) => new([.. xs.Select(x => (JsonNode?)JsonValue.Create(x))]);

    /// <summary>String(input[key] ?? "") (道具の入力)</summary>
    public static string Arg(JsonElement input, string key)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty(key, out var v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => "",
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => Number(v.GetDouble()),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Array => string.Join(",", v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.GetRawText())),
            _ => "[object Object]",
        };
    }

    /// <summary>process.env の代わり</summary>
    public static Func<string, string?> Env(Func<string, string?>? env) => env ?? Environment.GetEnvironmentVariable;

    // ---- 文字

    /// <summary>String.prototype.slice(start, end)。範囲の外は丸める (負の数は後ろから)</summary>
    public static string Slice(string s, int start, int? end = null)
    {
        var len = s.Length;
        var a = start < 0 ? Math.Max(0, len + start) : Math.Min(start, len);
        var e = end is not { } en ? len : en < 0 ? Math.Max(0, len + en) : Math.Min(en, len);
        return e <= a ? "" : s[a..e];
    }

    /// <summary>Array.prototype.slice(start, end)。負の数は後ろから</summary>
    public static List<T> Slice<T>(IReadOnlyList<T> xs, int start, int? end = null)
    {
        var len = xs.Count;
        var a = start < 0 ? Math.Max(0, len + start) : Math.Min(start, len);
        var e = end is not { } en ? len : en < 0 ? Math.Max(0, len + en) : Math.Min(en, len);
        var output = new List<T>();
        for (var i = a; i < e; i++) output.Add(xs[i]);
        return output;
    }

    /// <summary>Array.prototype.slice (<see cref="Slice{T}"/> と同じ)</summary>
    public static List<T> SliceList<T>(IReadOnlyList<T> xs, int start, int? end = null) => Slice(xs, start, end);

    /// <summary>prompts.ts の cut: n 字を超えたら切って … を付ける</summary>
    public static string Cut(string s, int n) => s.Length > n ? $"{Slice(s, 0, n)}…" : s;

    /// <summary>[a, b].join(sep)</summary>
    public static string Join(string sep, IEnumerable<string> xs) => string.Join(sep, xs);

    /// <summary>s.split(w).length - 1 (重ならない出現の数。w が空なら字数)</summary>
    public static int CountOf(string s, string w)
    {
        if (w.Length == 0) return s.Length;
        var n = 0;
        for (var i = s.IndexOf(w, StringComparison.Ordinal); i >= 0; i = s.IndexOf(w, i + w.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    /// <summary>s.split(p).length - 1 (p が空なら字数 - 1、空の文字なら -1)</summary>
    public static int CountSplit(string s, string p)
    {
        if (p.Length == 0) return s.Length == 0 ? -1 : s.Length - 1;
        return CountOf(s, p);
    }

    /// <summary>"x".repeat(n)</summary>
    public static string Repeat(string s, int n)
    {
        var sb = new StringBuilder(s.Length * Math.Max(0, n));
        for (var i = 0; i < n; i++) sb.Append(s);
        return sb.ToString();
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

    /// <summary>Math.round(x) の結果を文字に (NaN はそのまま NaN)</summary>
    public static string RoundText(double x) => double.IsFinite(x) ? Number(Math.Floor(x + 0.5)) : Number(x);

    /// <summary>数を文字にしたときの JS の書き方 (`${n}`)</summary>
    public static string Num(double d) => Number(d);

    public static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>`${x}` で x が undefined かもしれない数 (undefined と書かれる)</summary>
    public static string Num(int? n) => n is { } v ? Num(v) : "undefined";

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
        return (neg && q != 0 ? "-" : neg ? "-" : "") + s;
    }

    /// <summary>Number.prototype.toFixed (<see cref="Fixed"/> と同じ)</summary>
    public static string ToFixed(double d, int digits) => Fixed(d, digits);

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

    /// <summary>x.toPrecision(p)</summary>
    public static string ToPrecision(double x, int p)
    {
        if (!double.IsFinite(x)) return Number(x);
        if (x == 0) return p == 1 ? "0" : "0." + new string('0', p - 1);
        var neg = x < 0;
        var a = Math.Abs(x);
        // E 書式で丸め (桁上がりも含めて) を済ませ、指数で固定小数か指数表記かを決める
        var es = a.ToString("E" + (p - 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        var ei = es.IndexOf('E');
        var mant = es[..ei].Replace(".", "", StringComparison.Ordinal);
        var e = int.Parse(es[(ei + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        string output;
        if (e < -6 || e >= p)
            output = mant[..1] + (p > 1 ? "." + mant[1..] : "") + "e" + (e < 0 ? "-" : "+") + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
        else if (e >= 0)
            output = mant[..(e + 1)] + (p > e + 1 ? "." + mant[(e + 1)..] : "");
        else
            output = "0." + new string('0', -e - 1) + mant;
        return neg ? "-" + output : output;
    }

    // ---- 日付

    /// <summary>Date.parse(iso)。読めなければ NaN</summary>
    public static double DateParse(string? iso) => Time.Ms(iso);

    [GeneratedRegex(@"^(?:[A-Za-z]{3,9},?\s+)?(\d{1,2})[\s-]+([A-Za-z]{3,9})[\s-]+(\d{2,4})(?:\s+(\d{1,2}):(\d{2})(?::(\d{2}))?)?\s*(GMT|UTC?|Z|[+-]\d{2}:?\d{2}|[ECMP][SD]T)?(?:\s*\(.*\))?\z", RegexOptions.IgnoreCase)]
    private static partial Regex Rfc2822();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}\z")]
    private static partial Regex DateOnly();

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>new Date(text) に近い読み方 (ISO と RSS の RFC 2822)。読めなければ null (Invalid Date)</summary>
    public static DateTimeOffset? ParseDate(string text)
    {
        var t = Trim(text);
        if (t == "") return null;
        if (DateOnly().IsMatch(t))
            return DateTimeOffset.TryParseExact(t, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : null;
        var m = Rfc2822().Match(t);
        if (m.Success)
        {
            var mon = Array.IndexOf(Months, m.Groups[2].Value[..3].ToLowerInvariant());
            if (mon < 0) return null;
            var day = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var year = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            if (m.Groups[3].Value.Length == 2) year += year < 50 ? 2000 : 1900;
            var h = m.Groups[4].Success ? int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) : 0;
            var mi = m.Groups[5].Success ? int.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture) : 0;
            var s = m.Groups[6].Success ? int.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture) : 0;
            if (day < 1 || day > DateTime.DaysInMonth(year, mon + 1) || h > 24 || mi > 59 || s > 59) return null;
            var local = new DateTime(year, mon + 1, day, 0, 0, 0, DateTimeKind.Unspecified).AddHours(h).AddMinutes(mi).AddSeconds(s);
            var zone = m.Groups[7].Success ? m.Groups[7].Value.ToUpperInvariant() : null;
            TimeSpan? offset = zone switch
            {
                null => null,
                "GMT" or "UT" or "UTC" or "Z" => TimeSpan.Zero,
                "EST" => TimeSpan.FromHours(-5),
                "EDT" => TimeSpan.FromHours(-4),
                "CST" => TimeSpan.FromHours(-6),
                "CDT" => TimeSpan.FromHours(-5),
                "MST" => TimeSpan.FromHours(-7),
                "MDT" => TimeSpan.FromHours(-6),
                "PST" => TimeSpan.FromHours(-8),
                "PDT" => TimeSpan.FromHours(-7),
                _ => Offset(zone),
            };
            if (offset is { } o) return new DateTimeOffset(local, o).ToUniversalTime();
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUniversalTime();
        }
        // ISO の日時。時差の無いものはローカル時刻 (JS と同じ)
        return DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var any)
            ? any.ToUniversalTime()
            : null;
    }

    /// <summary>new Date(text).getTime() (読めなければ NaN)</summary>
    public static double ParseDateMs(string text) => ParseDate(text) is { } d ? d.ToUnixTimeMilliseconds() : double.NaN;

    private static TimeSpan Offset(string z)
    {
        var sign = z[0] == '-' ? -1 : 1;
        var d = z[1..].Replace(":", "", StringComparison.Ordinal);
        var h = int.Parse(d[..2], CultureInfo.InvariantCulture);
        var m = int.Parse(d[2..], CultureInfo.InvariantCulture);
        return sign * new TimeSpan(h, m, 0);
    }

    // ---- URL

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]*:")]
    private static partial Regex Scheme();

    /// <summary>new URL(raw)。読めなければ null (JS は投げる)</summary>
    public static Uri? ParseUrl(string raw)
    {
        var t = Trim(raw);
        if (!Scheme().IsMatch(t)) return null;
        return Uri.TryCreate(t, UriKind.Absolute, out var u) ? u : null;
    }

    /// <summary>url.toString() (href)</summary>
    public static string Href(Uri u) => u.AbsoluteUri;

    /// <summary>url.hostname (IPv6 は [] 付き)</summary>
    public static string Hostname(Uri u) =>
        u.HostNameType == UriHostNameType.IPv6 ? "[" + u.IdnHost.Trim('[', ']') + "]" : u.IdnHost.ToLowerInvariant();

    /// <summary>url.host (既定でない port を付ける)</summary>
    public static string Host(Uri u) => u.IsDefaultPort ? Hostname(u) : $"{Hostname(u)}:{u.Port.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>url.pathname</summary>
    public static string Pathname(Uri u) => u.AbsolutePath;

    /// <summary>url.protocol</summary>
    public static string Protocol(Uri u) => u.Scheme + ":";

    /// <summary>encodeURIComponent</summary>
    public static string EncodeURIComponent(string s)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            var c = (char)b;
            if (b < 0x80 && (char.IsAsciiLetterOrDigit(c) || "-_.!~*'()".Contains(c))) sb.Append(c);
            else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>new URLSearchParams({...}).toString() (application/x-www-form-urlencoded)</summary>
    public static string SearchParams(params (string Key, string Value)[] ps) =>
        string.Join("&", ps.Select(p => FormEncode(p.Key) + "=" + FormEncode(p.Value)));

    /// <summary>new URLSearchParams(pairs).toString()</summary>
    public static string FormEncode(IEnumerable<KeyValuePair<string, string>> pairs) =>
        string.Join("&", pairs.Select(p => FormEncode(p.Key) + "=" + FormEncode(p.Value)));

    private static string FormEncode(string s)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            var c = (char)b;
            if (b < 0x80 && (char.IsAsciiLetterOrDigit(c) || "*-._".Contains(c))) sb.Append(c);
            else if (c == ' ') sb.Append('+');
            else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    // ---- IP (node:net の isIP)

    [GeneratedRegex(@"^(?:(?:25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9][0-9]|[0-9])\.){3}(?:25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9][0-9]|[0-9])\z")]
    private static partial Regex V4();

    /// <summary>isIP: 4 / 6 / 0</summary>
    public static int IsIP(string s)
    {
        if (V4().IsMatch(s)) return 4;
        if (s.Contains(':') && IPAddress.TryParse(s, out var a) && a.AddressFamily == AddressFamily.InterNetworkV6) return 6;
        return 0;
    }

    // ---- バイト列

    /// <summary>new TextDecoder().decode(bytes) (UTF-8、先頭の BOM は落とす、壊れた並びは U+FFFD)</summary>
    public static string DecodeUtf8(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) bytes = bytes[3..];
        return Encoding.UTF8.GetString(bytes);
    }
}
