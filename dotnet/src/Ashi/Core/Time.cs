using System.Globalization;

namespace Ashi.Core;

/// <summary>
/// 時刻。状態ファイルには JS の toISOString と同じ形 (UTC・ミリ秒 3 桁・Z) で書く。
/// 1 日の区切りと頭に見せる時刻はローカル時刻 (クラスタは TZ=Asia/Tokyo)。
/// </summary>
public static class Time
{
    /// <summary>new Date().toISOString() と同じ形</summary>
    public static string Iso(DateTimeOffset t) =>
        t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>テストで時刻を止めるときは、呼ぶ側が now を渡す。ここは本物の今</summary>
    public static DateTimeOffset Now() => DateTimeOffset.UtcNow;

    private static readonly string[] WithTime =
    [
        "yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
        // 頭に見せる「YYYY-MM-DD HH:mm」(localStamp) も JS はローカル時刻として読む
        "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss",
    ];

    /// <summary>
    /// ISO の文字列を読む (new Date(iso) と同じく、オフセットの無い日時はローカル時刻、日付だけなら UTC)。
    /// ISO でない形は読まない。読めなければ null
    /// </summary>
    public static DateTimeOffset? Parse(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return null;
        if (DateTimeOffset.TryParseExact(iso, WithTime, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var t))
            return t;
        return DateTimeOffset.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : null;
    }

    /// <summary>
    /// TZ を渡したのに時間帯の表が無いと、.NET は黙って UTC にする (1 日の区切りが 9 時間ずれる)。起動時に確かめて止める
    /// </summary>
    public static void EnsureZone(Func<string, string?> env)
    {
        var tz = env("TZ")?.TrimStart(':');
        if (string.IsNullOrEmpty(tz) || tz is "UTC" or "Etc/UTC" or "UTC0") return;
        if (TimeZoneInfo.Local.Id is "UTC" or "Etc/UTC")
            throw new InvalidOperationException($"TZ={tz} の時間帯の表が見つからない (/usr/share/zoneinfo)");
    }

    /// <summary>Date.getTime() と同じミリ秒。読めなければ NaN</summary>
    public static double Ms(string? iso) => Parse(iso) is { } t ? t.ToUnixTimeMilliseconds() : double.NaN;

    public static double Ms(DateTimeOffset t) => t.ToUnixTimeMilliseconds();

    public static DateTimeOffset FromMs(double ms) => DateTimeOffset.FromUnixTimeMilliseconds((long)ms);

    /// <summary>ローカル時刻にする (TZ の環境変数に従う)</summary>
    public static DateTime Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, Zone ?? TimeZoneInfo.Local).DateTime;

    /// <summary>テストで時間帯を替える口 (null なら TZ の環境変数に従う)</summary>
    internal static TimeZoneInfo? Zone { get; set; }

    /// <summary>ローカル時刻の YYYY-MM-DD (state.ts の localDay)</summary>
    public static string LocalDay(DateTimeOffset t) => Local(t).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// ISO の時刻を、日記の見出しと同じローカル時刻の YYYY-MM-DD HH:mm にする (state.ts の localStamp)。
    /// 読めなければ先頭 16 字の T を空白にしたもの
    /// </summary>
    public static string LocalStamp(string iso)
    {
        if (Parse(iso) is not { } t)
        {
            var head = iso.Length > 16 ? iso[..16] : iso;
            var i = head.IndexOf('T', StringComparison.Ordinal);
            return i < 0 ? head : string.Concat(head.AsSpan(0, i), " ", head.AsSpan(i + 1));
        }
        return Local(t).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>ローカル時刻の HH:mm (Date.toTimeString().slice(0, 5))</summary>
    public static string LocalHm(DateTimeOffset t) => Local(t).ToString("HH:mm", CultureInfo.InvariantCulture);
}
