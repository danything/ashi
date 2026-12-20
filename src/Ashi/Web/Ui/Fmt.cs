using System.Globalization;
using Ashi.Core;

namespace Ashi.Web.Ui;

/// <summary>
/// 画面の表示の書き方 (lib/format.ts と、画面の中の小さな関数)。
/// 時刻はサーバーの時刻帯で書く (Svelte 版はブラウザで描き直していた。クラスタは TZ=Asia/Tokyo で同じになる)
/// </summary>
public static class Fmt
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>YYYY/MM/DD HH:mm (ローカル)。無ければ空</summary>
    public static string When(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return "";
        if (Time.Parse(iso) is not { } t) return "NaN/NaN/NaN NaN:NaN";
        return Time.Local(t).ToString("yyyy/MM/dd HH:mm", Inv);
    }

    /// <summary>String.prototype.slice (範囲外は丸める。負の数は後ろから)</summary>
    public static string Slice(string s, int start, int? end = null)
    {
        var len = s.Length;
        var a = start < 0 ? Math.Max(len + start, 0) : Math.Min(start, len);
        var e = end ?? len;
        var b = e < 0 ? Math.Max(len + e, 0) : Math.Min(e, len);
        return b > a ? s[a..b] : "";
    }

    /// <summary>toFixed(n)</summary>
    public static string Fixed(double v, int digits) => v.ToString("F" + digits.ToString(Inv), Inv);

    /// <summary>String(n) (数の書き方は JS と同じく最短)</summary>
    public static string Num(double v) => v.ToString("R", Inv);

    public static string Usd(double n) => $"${Fixed(n, n < 1 ? 3 : 2)}";

    public static string Track(string? track) => track switch
    {
        "owner" => "先回り",
        "self" => "個性",
        _ => "",
    };

    /// <summary>トークン数を 36.6M・370K のように縮めて出す</summary>
    public static string Tokens(double n) =>
        n >= 1e6 ? $"{Fixed(n / 1e6, 1)}M" : n >= 1e3 ? $"{ConfigRules.Round(n / 1e3)}K" : Num(n);

    public static string Pct(double a, double b) => $"{Math.Min(100, ConfigRules.Round(a / Math.Max(b, 1e-9) * 100))}%";

    /// <summary>toLocaleString() (3 桁ごとのカンマ)</summary>
    public static string Grouped(long n) => n.ToString("#,0", Inv);
}
