using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ashi.Legs;

/// <summary>
/// tools 組 (tools・archive・papers・sheets・feeds・news・map) で使う、JS と同じ振る舞いの小さな部品。
/// URL・文字の切り出し・数の書き方・空白・日付の読み方を Bun 版に揃える
/// </summary>
internal static partial class WebJs
{
    /// <summary>JS の正規表現の \s と同じ文字 (C# の \s とは範囲が違う)。[...] の中に入れて使う</summary>
    public const string S = @"\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff";

    /// <summary>JS の String.prototype.trim が落とす文字か</summary>
    public static bool IsJsSpace(char c) => c switch
    {
        '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00a0' or '\u1680' or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff' => true,
        >= '\u2000' and <= '\u200a' => true,
        _ => false,
    };

    /// <summary>s.trim()</summary>
    public static string Trim(string s)
    {
        var a = 0;
        var b = s.Length;
        while (a < b && IsJsSpace(s[a])) a++;
        while (b > a && IsJsSpace(s[b - 1])) b--;
        return s[a..b];
    }

    /// <summary>s.slice(start, end)。範囲外は丸める (負の数は後ろから)</summary>
    public static string Slice(string s, int start, int? end = null)
    {
        var len = s.Length;
        var a = start < 0 ? Math.Max(0, len + start) : Math.Min(start, len);
        var e = end ?? len;
        var b = e < 0 ? Math.Max(0, len + e) : Math.Min(e, len);
        return b <= a ? "" : s[a..b];
    }

    /// <summary>JS の String(x) (数)</summary>
    public static string Number(double x)
    {
        if (double.IsNaN(x)) return "NaN";
        if (double.IsPositiveInfinity(x)) return "Infinity";
        if (double.IsNegativeInfinity(x)) return "-Infinity";
        if (x == 0) return "0";
        // 最短の往復できる桁 (R) から、仮数の桁と指数を取り出して JS の決まりで並べ直す
        var shortest = x.ToString("R", CultureInfo.InvariantCulture);
        var neg = shortest.StartsWith('-');
        if (neg) shortest = shortest[1..];
        string digits;
        int exp;
        var ei = shortest.IndexOfAny(['E', 'e']);
        var mant = ei < 0 ? shortest : shortest[..ei];
        var e10 = ei < 0 ? 0 : int.Parse(shortest[(ei + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var dot = mant.IndexOf('.');
        var intPart = dot < 0 ? mant : mant[..dot];
        var frac = dot < 0 ? "" : mant[(dot + 1)..];
        digits = (intPart + frac).TrimStart('0');
        var lead = (intPart + frac).Length - (intPart + frac).TrimStart('0').Length;
        // 小数点の位置 (digits の先頭から数えて)
        exp = intPart.Length - lead + e10;
        digits = digits.TrimEnd('0');
        if (digits == "") return "0";
        var k = digits.Length;
        var n = exp;
        string output;
        if (k <= n && n <= 21) output = digits + new string('0', n - k);
        else if (0 < n && n <= 21) output = digits[..n] + "." + digits[n..];
        else if (-6 < n && n <= 0) output = "0." + new string('0', -n) + digits;
        else
        {
            var e = n - 1;
            var es = (e < 0 ? "-" : "+") + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
            output = k == 1 ? digits + "e" + es : digits[..1] + "." + digits[1..] + "e" + es;
        }
        return neg ? "-" + output : output;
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
        {
            output = mant[..1] + (p > 1 ? "." + mant[1..] : "") + "e" + (e < 0 ? "-" : "+") + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
        }
        else if (e >= 0)
        {
            output = mant[..(e + 1)] + (p > e + 1 ? "." + mant[(e + 1)..] : "");
        }
        else
        {
            output = "0." + new string('0', -e - 1) + mant;
        }
        return neg ? "-" + output : output;
    }

    /// <summary>Math.round(x) の結果を文字に (NaN はそのまま NaN)</summary>
    public static string RoundText(double x) => double.IsFinite(x) ? Number(Math.Floor(x + 0.5)) : Number(x);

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

    // ---- 頭の入力 (unknown)

    /// <summary>String(input[key] ?? "")</summary>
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

    // ---- JSON の値 (JS の読み方)

    /// <summary>文字なら文字、そうでなければ null</summary>
    public static string? Str(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    /// <summary>`${x}` の x (null / undefined を含む)。missing は undefined</summary>
    public static string Tpl(JsonNode? n, bool missing = false)
    {
        if (n is null) return missing ? "undefined" : "null";
        if (n is JsonValue v)
            return v.GetValueKind() switch
            {
                JsonValueKind.String => v.GetValue<string>(),
                JsonValueKind.Number => Number(v.GetValue<double>()),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => "null",
            };
        return n is JsonArray a ? string.Join(",", a.Select(x => x is null ? "" : Tpl(x))) : "[object Object]";
    }

    /// <summary>x ?? が通す値か (null でも undefined でもない)</summary>
    public static bool Has(JsonNode? n) => n is not null && !(n is JsonValue v && v.GetValueKind() == JsonValueKind.Null);

    /// <summary>Boolean(x)</summary>
    public static bool Truthy(JsonNode? n) => n switch
    {
        null => false,
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>() != "",
            JsonValueKind.Number => v.GetValue<double>() is var d && d != 0 && !double.IsNaN(d),
            JsonValueKind.True => true,
            _ => false,
        },
        _ => true,
    };

    /// <summary>a?.b (a がオブジェクトでなければ null)</summary>
    public static JsonNode? Get(JsonNode? n, string key) => n is JsonObject o ? o[key] : null;

    /// <summary>a?.[i]</summary>
    public static JsonNode? At(JsonNode? n, int i) => n is JsonArray a && i >= 0 && i < a.Count ? a[i] : null;

    // ---- 日付 (new Date(text))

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

    // ---- バイト列

    /// <summary>new TextDecoder().decode(bytes) (UTF-8、先頭の BOM は落とす、壊れた並びは U+FFFD)</summary>
    public static string DecodeUtf8(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) bytes = bytes[3..];
        return Encoding.UTF8.GetString(bytes);
    }
}
