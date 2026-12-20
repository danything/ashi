using System.Globalization;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>
/// 世の中の動きを、見出しだけ目にしておく (legs/news.ts)。
/// - 見出しだけを読む (中身は読まない)。頭は呼ばないので費用はかからない
/// - 数日で忘れる (keepDays)
/// - 見せるのは話すときと X で返すときだけ。持ち主の地図にも問い探しにも入れない
/// - 目にしなかったことは知らない。そのときは知ったかぶりせずに聞く
/// </summary>
public static partial class News
{
    private const int MaxItems = 60;
    private const int Show = 30;

    [GeneratedRegex("^www[0-9]*\\.")]
    private static partial Regex Www();

    public static async Task<NewsState?> RefreshNews(Store store, DateTimeOffset now, GetDeps? deps = null, CancellationToken ct = default)
    {
        var cfg = store.Config();
        if (!cfg.News.Enabled || cfg.News.Feeds.Count == 0) return null;
        var prev = store.News();
        if (!string.IsNullOrEmpty(prev.LastAt) && Time.Ms(now) - WebJs.ParseDateMs(prev.LastAt) < cfg.News.EveryHours * 3600e3)
            return null;
        var fresh = new List<NewsItem>();
        foreach (var url in cfg.News.Feeds)
        {
            try
            {
                var r = await Tools.SafeGet(url, cfg, deps, ct: ct);
                if (r.Status >= 400) continue;
                var source = Www().Replace(WebJs.Hostname(WebJs.ParseUrl(url) ?? throw new UriFormatException(url)), "", 1);
                foreach (var it in Feeds.ParseFeed(r.Body).Take(30))
                {
                    var at = !string.IsNullOrEmpty(it.At) ? WebJs.ParseDate(it.At) : now;
                    fresh.Add(new NewsItem
                    {
                        Title = WebJs.Slice(it.Title, 0, 120),
                        At = at is { } a ? Time.Iso(a) : Time.Iso(now),
                        Source = source,
                    });
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // 読めなかった配信元は飛ばす (ニュースは無くても話せる)
            }
        }
        var next = MergeNews(prev.Items, fresh, now, cfg.News);
        var state = new NewsState { LastAt = Time.Iso(now), Items = next };
        store.SaveNews(state);
        return state;
    }

    /// <summary>見出しを重ねて、keepDays を過ぎたものを忘れる。新しい順</summary>
    public static List<NewsItem> MergeNews(IReadOnlyList<NewsItem> prev, IReadOnlyList<NewsItem> fresh, DateTimeOffset now, NewsConfig cfg)
    {
        var byTitle = new Dictionary<string, NewsItem>(StringComparer.Ordinal);
        foreach (var it in prev.Concat(fresh)) byTitle.TryAdd(it.Title, it);
        var cutoff = Time.Ms(now) - cfg.KeepDays * 86400e3;
        return byTitle.Values
            .Where(it => WebJs.ParseDateMs(it.At) >= cutoff)
            .OrderByDescending(it => it.At, StringComparer.Ordinal)
            .Take(MaxItems)
            .ToList();
    }

    /// <summary>話すときに見せる形</summary>
    public static string NewsText(IReadOnlyList<NewsItem> items)
    {
        if (items.Count == 0) return "(この数日、ニュースは目にしていない)";
        static string Md(string iso)
        {
            if (WebJs.ParseDate(iso) is not { } d) return "NaN/NaN";
            var l = Time.Local(d);
            return $"{l.Month.ToString(CultureInfo.InvariantCulture)}/{l.Day.ToString(CultureInfo.InvariantCulture)}";
        }
        return string.Join("\n", items.Take(Show).Select(it => $"- {Md(it.At)} {it.Title}"));
    }

    /// <summary>プロンプトに置く段落。見出しだけ見ていることと、無いことは知らないことを伝える</summary>
    public static string NewsBlock(IReadOnlyList<NewsItem> items) =>
        $"""
        この数日に目にしたニュースの見出し(眺めただけで、記事の中身は読んでいない):
        {NewsText(items)}
        ここに無い出来事は知らない。知ったかぶりせず、相手に聞くこと。見出ししか見ていないので、中身は断定しない。
        """;
}
