using System.Globalization;
using System.Text;

namespace Ashi;

/// <summary>
/// プロンプトの文字を JS と 1 字も違えずに組むための小道具 (slice・trim・数の書き方)。
/// prompts.ts と legs/style.ts の写しで使う
/// </summary>
internal static class JsCompat
{
    /// <summary>JS の \s と同じ文字 (正規表現の文字クラスの中に入れる形)</summary>
    public const string Space = @"\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff";

    private static bool IsJsSpace(char c) => c switch
    {
        '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00a0' or '\u1680' or '\u2028' or '\u2029' or '\u202f'
            or '\u205f' or '\u3000' or '\ufeff' => true,
        >= '\u2000' and <= '\u200a' => true,
        _ => false,
    };

    /// <summary>String.prototype.trim</summary>
    public static string Trim(string s)
    {
        var a = 0;
        var b = s.Length;
        while (a < b && IsJsSpace(s[a])) a++;
        while (b > a && IsJsSpace(s[b - 1])) b--;
        return s[a..b];
    }

    /// <summary>String.prototype.slice (負の位置は後ろから、範囲外は丸める)</summary>
    public static string Slice(string s, int start, int? end = null)
    {
        var n = s.Length;
        var a = start < 0 ? Math.Max(0, n + start) : Math.Min(start, n);
        var e = end ?? n;
        var b = e < 0 ? Math.Max(0, n + e) : Math.Min(e, n);
        return b > a ? s[a..b] : "";
    }

    /// <summary>Array.prototype.slice</summary>
    public static List<T> Slice<T>(IReadOnlyList<T> xs, int start, int? end = null)
    {
        var n = xs.Count;
        var a = start < 0 ? Math.Max(0, n + start) : Math.Min(start, n);
        var e = end ?? n;
        var b = e < 0 ? Math.Max(0, n + e) : Math.Min(e, n);
        var output = new List<T>();
        for (var i = a; i < b; i++) output.Add(xs[i]);
        return output;
    }

    /// <summary>prompts.ts の cut: n 字を超えたら切って … を付ける</summary>
    public static string Cut(string s, int n) => s.Length > n ? $"{Slice(s, 0, n)}…" : s;

    /// <summary>数を文字にしたときの JS の書き方 (`${n}`)。整数は小数点を付けない</summary>
    public static string Num(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsPositiveInfinity(d)) return "Infinity";
        if (double.IsNegativeInfinity(d)) return "-Infinity";
        if (d == 0) return "0";
        return d.ToString("R", CultureInfo.InvariantCulture);
    }

    public static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>`${x}` で x が undefined かもしれない数 (undefined と書かれる)</summary>
    public static string Num(int? n) => n is { } v ? Num(v) : "undefined";

    /// <summary>Number.prototype.toFixed (正の数。JS と同じく、ちょうど真ん中は大きい側へ)</summary>
    /// (.NET の "F" はちょうど真ん中 (0.125 など) を偶数へ丸めて JS と違うので、double の正確な値から自分で出す)
    public static string ToFixed(double d, int digits)
    {
        if (double.IsNaN(d)) return "NaN";
        if (Math.Abs(d) >= 1e21 || double.IsInfinity(d)) return Num(d);
        var sign = d < 0 ? "-" : "";
        var x = Math.Abs(d);
        // x = m * 2^e (正確に)
        var bits = BitConverter.DoubleToInt64Bits(x);
        var exp = (int)((bits >> 52) & 0x7FF);
        var man = bits & 0xFFFFFFFFFFFFFL;
        if (exp == 0) exp = 1;
        else man |= 1L << 52;
        var e = exp - 1075;
        var num = new System.Numerics.BigInteger(man) * System.Numerics.BigInteger.Pow(10, digits);
        System.Numerics.BigInteger n;
        if (e >= 0) n = num << e;
        else
        {
            var den = System.Numerics.BigInteger.One << -e;
            n = System.Numerics.BigInteger.DivRem(num, den, out var r);
            // 近いほう。ちょうど真ん中なら大きいほう (Number.prototype.toFixed)
            if (r * 2 >= den) n += 1;
        }
        var s = n.ToString(CultureInfo.InvariantCulture);
        if (digits == 0) return sign + s;
        s = s.PadLeft(digits + 1, '0');
        return $"{sign}{s[..^digits]}.{s[^digits..]}";
    }

    /// <summary>[a, b].join(sep)</summary>
    public static string Join(string sep, IEnumerable<string> xs) => string.Join(sep, xs);

    /// <summary>s.split(p).length - 1 (p が空なら字数 - 1、空の文字なら -1)</summary>
    public static int CountSplit(string s, string p)
    {
        if (p.Length == 0) return s.Length == 0 ? -1 : s.Length - 1;
        var n = 0;
        var i = 0;
        while ((i = s.IndexOf(p, i, StringComparison.Ordinal)) >= 0)
        {
            n++;
            i += p.Length;
        }
        return n;
    }

    /// <summary>"x".repeat(n)</summary>
    public static string Repeat(string s, int n)
    {
        var sb = new StringBuilder(s.Length * Math.Max(0, n));
        for (var i = 0; i < n; i++) sb.Append(s);
        return sb.ToString();
    }
}
