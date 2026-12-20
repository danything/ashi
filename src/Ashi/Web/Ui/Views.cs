using System.Text.RegularExpressions;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Web.Ui;

/// <summary>持ち主の地図 (OwnerPane)</summary>
public sealed record OwnerFeed(Feed Feed, FeedState? State, bool Requested);

public sealed record OwnerView(List<OwnerFeed> Feeds, double FeedMinHours, string Html, List<Source> Sources, int Pending, int ProfileEvery);

/// <summary>弾かれたこと (BlockedPane)</summary>
public sealed record BlockedRow(BlockerRecord B, string RemedyHtml);

public sealed record BlockedView(List<BlockedRow> Open, List<BlockedRow> Closed);

/// <summary>日記 (DiaryPane)</summary>
public sealed record DiaryView(string? Day, List<string> Days, string Html);

/// <summary>
/// 画面の材料 (lib/server/views.ts)。束ねた画面 (ノート | 日記、自分 | 持ち主の地図、改善案 | 弾かれたこと) は
/// 2 つ分を並べて見せるので、読み出しをここにまとめて両方の画面から使う。
/// フォームの送り先は元の画面 (/owner・/blocked) の actions のまま
/// </summary>
public static partial class Views
{
    public static OwnerView Owner(Store store)
    {
        var walk = store.Walk();
        var cfg = store.Config();
        var states = store.FeedStates();
        var sources = store.Sources();
        sources.Reverse();
        return new(
            cfg.Feeds.Select(f => new OwnerFeed(f, states.GetValueOrDefault(f.Id), walk.CrawlRequests.Contains(f.Id))).ToList(),
            cfg.FeedMinHours,
            Markdown.Md(store.Owner()),
            sources,
            store.MaterialCount() - walk.ProfiledMaterials,
            cfg.ProfileEvery);
    }

    public static BlockedView Blocked(Store store)
    {
        var all = store.Blockers().Values
            .OrderByDescending(b => b.LastAt, StringComparer.Ordinal)
            .Select(b => new BlockedRow(b, Markdown.Md(b.Remedy)))
            .ToList();
        return new(all.Where(b => Blockers.IsOpen(b.B)).ToList(), all.Where(b => !Blockers.IsOpen(b.B)).Take(30).ToList());
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.ECMAScript)]
    private static partial Regex DayPattern();

    /// <summary>日記。day が無いか形が違えば、いちばん新しい日</summary>
    public static DiaryView Diary(Store store, string? day)
    {
        var days = store.DiaryDays();
        var pick = !string.IsNullOrEmpty(day) && DayPattern().IsMatch(day) && days.Contains(day) ? day : days.FirstOrDefault();
        return new(pick, days, pick is not null ? Markdown.Md(store.Diary(pick)) : "");
    }
}
