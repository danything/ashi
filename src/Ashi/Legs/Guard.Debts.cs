using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>確かめの借り 1 本分の主張。Quote は言った文 (主張と同じなら無し)、Covers は一緒に閉じる言い方</summary>
public sealed record ClaimBundle(string Claim, string? Quote, List<string> Covers);

public static partial class Guard
{
    /// <summary>主張の中身の 2 字の組のうち、これ以上が出ている文を、言った文とみなす</summary>
    public const double QuoteMin = 0.4;

    /// <summary>短い主張の中身の 2 字の組のうち、これ以上を含む主張は、短い主張を含む複合文とみなす</summary>
    public const double CoverMin = 0.8;

    /// <summary>
    /// 同じ返事から出た主張を束ねる。同じ文から出たもの同士と、別の主張を含む複合文は、短い主張を 1 本の借りにし、
    /// 残りはその結果で一緒に閉じる。どの文から出たか分からない主張と、前の発言を取り消す文 (向きが逆) は束ねない
    /// </summary>
    public static List<ClaimBundle> BundleClaims(IReadOnlyList<string> claims, IReadOnlyList<string> replies)
    {
        var said = replies.SelectMany((r, i) => Style.Sentences(r).Select(s => (Reply: i, Text: s, G: ContentGrams(s)))).ToList();
        var located = claims.Distinct().Select(claim =>
        {
            var g = ContentGramList(claim);
            var at = -1;
            var most = 0;
            for (var i = 0; g.Count >= ClaimGramsMin && i < said.Count; i++)
            {
                var n = g.Count(said[i].G.Contains);
                if (n <= most || (double)n / g.Count < QuoteMin) continue;
                (at, most) = (i, n);
            }
            return (Claim: claim, G: g, At: at);
        }).ToList();
        var under = new Dictionary<string, string>();
        var kept = new List<(string Claim, List<string> G, int At)>();
        foreach (var c in located.OrderBy(x => x.G.Count))
        {
            var parent = c.At < 0 || BackRef().IsMatch(c.Claim)
                ? default
                : kept.FirstOrDefault(k => k.At >= 0 && !BackRef().IsMatch(k.Claim)
                    && (k.At == c.At
                        || (said[k.At].Reply == said[c.At].Reply && (double)k.G.Count(c.G.Contains) / k.G.Count >= CoverMin)));
            if (parent.Claim is null) kept.Add(c);
            else under[c.Claim] = parent.Claim;
        }
        return located.Where(x => !under.ContainsKey(x.Claim)).Select(x =>
        {
            var quote = x.At < 0 ? null : Js.Slice(said[x.At].Text, 0, 200);
            return new ClaimBundle(
                x.Claim,
                quote is not null && NormalizeText(quote.TrimEnd('。')) != NormalizeText(x.Claim.TrimEnd('。')) ? quote : null,
                located.Where(y => under.TryGetValue(y.Claim, out var p) && p == x.Claim).Select(y => y.Claim).ToList());
        }).ToList();
    }

    /// <summary>作った確かめの問いに、言った文と一緒に閉じる言い方を持たせる</summary>
    public static Question WithSource(Question q, IReadOnlyList<ClaimBundle> bundles) =>
        bundles.FirstOrDefault(b => q.Text.StartsWith($"「{b.Claim}」は本当か", StringComparison.Ordinal)) is { } b
            ? q with { Quote = b.Quote, Covers = b.Covers.Count > 0 ? b.Covers : null }
            : q;

    /// <summary>言い切りを強める語。言い換えのときに足されやすいもの</summary>
    [GeneratedRegex("報告されて|知られて|示され|示した|証明|確立|明らかに|(?<!持ち)主に|ほとんど|最も|唯一|初めて|原因")]
    private static partial Regex Strengthening();

    /// <summary>言った文には無いのに、借りの主張に足されている強い語</summary>
    public static List<string> StrongerWords(Question q)
    {
        if (q.Quote is not { } quote) return [];
        // 「…」は本当か(持ち主に言ったこと) の、主張の部分だけを見る
        var end = q.Text.IndexOf("」は本当か", StringComparison.Ordinal);
        var claim = end < 0 ? q.Text : q.Text[..end];
        return Strengthening().Matches(claim).Concat(Style.Sweeping().Matches(claim)).Select(m => m.Value).Distinct()
            .Where(w => !quote.Contains(w, StringComparison.Ordinal)).ToList();
    }

    /// <summary>二次資料だけで閉じた借りのうち、一次の出典が見つかれば読み直すもの (新しい順に 5 本)</summary>
    public static List<Question> SecondaryShelf(IReadOnlyList<Question> qs) =>
        qs.Where(q => q.Status == "answered" && q.VerifyResult == "secondary")
            .OrderByDescending(q => q.LastVisitedAt ?? q.CreatedAt, StringComparer.Ordinal)
            .Take(5)
            .ToList();
}
