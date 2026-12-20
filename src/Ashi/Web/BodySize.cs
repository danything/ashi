using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;

namespace Ashi.Web;

/// <summary>
/// 受け取る本文の上限。Bun 版 (adapter-bun) と同じ環境変数 BODY_SIZE_LIMIT を同じ書き方で読む
/// (数に K・M・G を付けられる (1024 倍)。Infinity で上限なし。無ければ 512K)。
/// Kestrel の本文の上限と、フォームの値・ファイルの上限 (既定は値 4MB) の両方に当てる
/// </summary>
public static partial class BodySize
{
    public const long Default = 512 * 1024;

    [GeneratedRegex(@"^(?:\d+(?:\.\d*)?|\.\d+)(?:[KMG])?$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();

    /// <summary>上限のバイト数。null は上限なし</summary>
    public static long? Parse(string? value)
    {
        if (value is null) return Default;
        if (value == "Infinity") return null;
        if (!Pattern().IsMatch(value))
            throw new ArgumentException($"BODY_SIZE_LIMIT は K・M・G を付けられる 0 以上の数か Infinity: {value}");
        var multiplier = char.ToUpperInvariant(value[^1]) switch { 'K' => 1024L, 'M' => 1024L * 1024, 'G' => 1024L * 1024 * 1024, _ => 1L };
        var number = double.Parse(multiplier == 1 ? value : value[..^1], CultureInfo.InvariantCulture) * multiplier;
        if (number != Math.Floor(number) || number > 9007199254740991)
            throw new ArgumentException($"BODY_SIZE_LIMIT が整数のバイト数にならない: {value}");
        return (long)number;
    }

    public static void Apply(WebApplicationBuilder builder, long? limit)
    {
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = limit);
        builder.Services.Configure<FormOptions>(o =>
        {
            o.MultipartBodyLengthLimit = limit ?? long.MaxValue;
            o.ValueLengthLimit = (int)Math.Min(limit ?? int.MaxValue, int.MaxValue);
        });
    }
}
