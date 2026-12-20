using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>自己記述を変えたきっかけ (trigger: owner / x / stranger / reading / own、basis: evidence / pushback)</summary>
public sealed record SelfChange(string What, string Trigger, string Basis);

public sealed record ProposalsResult(List<Proposal> Proposals, List<string> Added);

public sealed record ReadDepth(string Text, int Shallow);

public static partial class Guard
{
    /// <summary>本文がこの字数 (空白を除く) に満たないノートは、書き損じとして扱う</summary>
    public const int NoteMinChars = 40;

    [GeneratedRegex(@"^\(?" + JsLike.Ws + @"*(x|dummy|tbd|todo|n/a|-|…|\.\.\.)" + JsLike.Ws + @"*\)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex(JsLike.Ws)]
    private static partial Regex OneSpace();

    /// <summary>
    /// 書き損じのノートか (本文が空・埋め草だけ)。理由を返す (Ashi の改善案、2026-10-19)
    /// </summary>
    public static string? BlankNote(string? title = null, string? summary = null, string? findings = null)
    {
        _ = summary;
        var body = OneSpace().Replace(findings ?? "", "");
        if (Placeholder().IsMatch(JsLike.Trim(title ?? ""))) return $"題が埋め草({title})";
        if (Placeholder().IsMatch(body)) return $"本文が埋め草({body})";
        if (body.Length < NoteMinChars) return $"本文が {body.Length} 字しかない";
        return null;
    }

    /// <summary>ノートの本文から、足が付けた題 (# …) と問いの行を除いた、頭が書いた分</summary>
    public static string NoteFindings(string body) =>
        JsLike.Trim(string.Join("\n", body.Split('\n').Where(l => !l.StartsWith("# ", StringComparison.Ordinal) && !l.StartsWith("問い: ", StringComparison.Ordinal))));

    private const int ClaimsMax = 8;

    /// <summary>外で確かめずに言ったこと。1 回 8 件まで、1 件 200 字まで</summary>
    public static List<string> AcceptClaims(JsonNode? v)
    {
        if (v is not JsonArray a) return [];
        return a.Select(JsLike.Str).OfType<string>()
            .Where(x => JsLike.Trim(x) != "")
            .Take(ClaimsMax)
            .Select(x => JsLike.Slice(JsLike.Trim(x), 0, 200))
            .ToList();
    }

    /// <summary>自分で付けた「確かめていない」の印</summary>
    private static readonly string[] UnverifiedMarks =
        ["記憶だけ", "記憶で言", "記憶頼み", "記憶の印象", "うろ覚え", "確かめていない", "確かめてない", "確かめられていない", "未確認", "たしか"];

    /// <summary>主張を控えた・断った文の言い方 (Ashi の改善案、2026-09-27・10-04)</summary>
    private static readonly string[] Declined =
    [
        "やめておく", "やめとく", "言わない", "言わずに", "言えない", "控える", "控えて", "避ける", "断定しない", "断言しない",
        "しないでおく", "ことにしない", "数えない",
        // 相手の話を前提にした断り (自分の主張ではない)
        "前提に", "前提と",
    ];

    private static readonly string[] SubstanceWords =
        [.. UnverifiedMarks, "だけど", "けど", "ですが", "だが", "ね", "よ", "です", "ます", "で言う", "言います"];

    /// <summary>印と前置き・語尾を除いた中身の長さ。短ければ、印だけの文 (「うろ覚えだけど。」)</summary>
    private static int Substance(string s) =>
        SpacePunctSymbol().Replace(SubstanceWords.Aggregate(s, (x, w) => x.Replace(w, "", StringComparison.Ordinal)), "").Length;

    [GeneratedRegex("(?<=[。!?!?])|\n")]
    private static partial Regex ClaimSplit();

    /// <summary>
    /// 発言の中から、自分で「確かめていない」の印を付けた文を抜き出す (Ashi の改善案、2026-09-27)
    /// </summary>
    public static List<string> MarkedClaims(IEnumerable<string> texts)
    {
        var output = new List<string>();
        foreach (var t in texts)
        {
            var sentences = ClaimSplit().Split(t).Select(JsLike.Trim).Where(x => x != "").ToList();
            for (var i = 0; i < sentences.Count; i++)
            {
                var x = sentences[i];
                if (!UnverifiedMarks.Any(m => x.Contains(m, StringComparison.Ordinal)) || Declined.Any(d => x.Contains(d, StringComparison.Ordinal)))
                    continue;
                // 印だけの文は、直前の文が主張の本体。合わせて 1 本にする (Ashi の改善案、2026-09-27)
                if (Substance(x) < 12)
                {
                    var prev = i > 0 ? sentences[i - 1] : null;
                    if (prev is not null && !Declined.Any(d => prev.Contains(d, StringComparison.Ordinal)) && Substance(prev) >= 12)
                        output.Add(JsLike.Slice($"{prev}{x}", 0, 200));
                    continue;
                }
                output.Add(JsLike.Slice(x, 0, 200));
            }
        }
        // 同じ主張から出た近い候補は 1 本に
        var uniq = new List<string>();
        foreach (var c in output)
        {
            var g = Bigrams(c);
            if (!uniq.Any(u => Jaccard(g, Bigrams(u)) >= Similar)) uniq.Add(c);
        }
        return uniq.Take(ClaimsMax).ToList();
    }

    /// <summary>頭の申告と足が拾ったものを合わせる (ほぼ同じ文は 1 つに)</summary>
    public static List<string> MergeClaims(IReadOnlyList<string> declared, IEnumerable<string> marked)
    {
        var output = new List<string>(declared);
        foreach (var m in marked)
        {
            var g = Bigrams(m);
            if (!output.Any(d => Jaccard(g, Bigrams(d)) >= Similar)) output.Add(m);
        }
        return output.Take(ClaimsMax).ToList();
    }

    /// <summary>二つの主張の重なり係数 (共通の bigram ÷ 短いほうの bigram の数)。bigram 4 つ未満は 0</summary>
    public static double Containment(string a, string b)
    {
        var x = Bigrams(a);
        var y = Bigrams(b);
        var small = Math.Min(x.Count, y.Count);
        if (small < 4) return 0;
        var n = x.Count(y.Contains);
        return (double)n / small;
    }

    /// <summary>これ以上重なっていれば、同じ会話から出た同じ主張とみなす</summary>
    public const double Contained = 0.6;

    /// <summary>同じ会話から出た二つの主張が、ほぼ同じか・片方がもう片方に含まれるか (Ashi の改善案、2026-10-28)</summary>
    public static bool SameClaim(string a, string b) => Containment(a, b) >= Contained;

    /// <summary>自分の前の発言を指す言い方</summary>
    [GeneratedRegex("さっき|先ほど|さきほど|先に言った|前に言った|上で言った")]
    private static partial Regex BackRef();

    [GeneratedRegex(@"^[\u3041-\u3096\u309d-\u309fー]+\z")]
    private static partial Regex HiraganaScript();

    /// <summary>ひらがなだけの bigram (助詞・語尾) を除いた、中身の語の bigram</summary>
    private static HashSet<string> ContentBigrams(string text) =>
        BigramList(text).Where(g => !HiraganaScript().IsMatch(g)).ToHashSet(StringComparer.Ordinal);

    /// <summary>取り消しの文と元の主張で、これだけ中身の語の bigram が重なれば組にする</summary>
    public const int PairMin = 3;

    /// <summary>
    /// 同じ会話から出た主張のうち、自分の前の発言を取り消す・言い直す文と、その元の主張の組
    /// ([取り消しの文, 元の主張])。Ashi の改善案、2026-11-06
    /// </summary>
    public static List<(string Retraction, string Original)> RetractionPairs(IReadOnlyList<string> claims)
    {
        var output = new List<(string, string)>();
        foreach (var c in claims)
        {
            if (!BackRef().IsMatch(c)) continue;
            var g = ContentBigrams(c);
            string? best = null;
            var most = 0;
            foreach (var o in claims)
            {
                if (o == c || BackRef().IsMatch(o)) continue;
                var h = ContentBigrams(o);
                var n = g.Count(h.Contains);
                if (n > most)
                {
                    best = o;
                    most = n;
                }
            }
            if (best is not null && most >= PairMin) output.Add((c, best));
        }
        return output;
    }

    /// <summary>確かめずに言ったことを、確かめる問いの形にする。where は「X で @誰々 さんに」など</summary>
    public static List<RawQuestion> ClaimQuestions(IEnumerable<string> claims, string where, string? label = null)
    {
        label ??= $"{where}言ったこと";
        return claims.Select(claim => new RawQuestion
        {
            Text = $"「{claim}」は本当か({label})",
            Theme = Select.VerifyTheme,
            Track = "self",
            Interest = 0.7,
            Importance = 0.9,
            Feasibility = 0.8,
        }).ToList();
    }

    private static readonly string[] Triggers = ["owner", "x", "stranger", "reading", "own"];
    private static readonly string[] Bases = ["evidence", "pushback"];

    /// <summary>内省で頭が申告した、自己記述を変えたきっかけ。形の正しいものを 5 件まで</summary>
    public static List<SelfChange> AcceptSelfChanges(JsonNode? v)
    {
        if (v is not JsonArray a) return [];
        var output = new List<SelfChange>();
        foreach (var c in a.Take(5))
        {
            var what = JsLike.Str(JsLike.Get(c, "what")) is { } w ? JsLike.Slice(JsLike.Trim(w), 0, 300) : "";
            var trigger = JsLike.Str(JsLike.Get(c, "trigger"));
            var basis = JsLike.Str(JsLike.Get(c, "basis"));
            if (what != "" && trigger is not null && Triggers.Contains(trigger) && basis is not null && Bases.Contains(basis))
                output.Add(new SelfChange(what, trigger, basis));
        }
        return output;
    }

    /// <summary>対話で頭が取った立場。新しいものを先頭に、20 件まで残す</summary>
    public static List<Stance> AddStances(IReadOnlyList<Stance>? prev, JsonNode? v, DateTimeOffset now)
    {
        var fresh = JsLike.Arr(v).Select(JsLike.Str).OfType<string>()
            .Where(x => JsLike.Trim(x) != "")
            .Take(3)
            .Select(text => new Stance { At = Time.Iso(now), Text = JsLike.Slice(JsLike.Trim(text), 0, 300) });
        return fresh.Concat(prev ?? []).Take(20).ToList();
    }

    /// <summary>抱えている問いが多すぎたら、点の低いものから手放す</summary>
    public static List<Question> TrimOpenQuestions(List<Question> qs, Config cfg)
    {
        // 次の一歩に書かれている問いは手放さない (点数が低くても、頭が歩くと約束したもの)
        var open = qs
            .Where(q => q.Status == "open")
            .OrderBy(q => q.Promised is > 0 ? 0 : 1)
            .ThenByDescending(Select.Score)
            .ToList();
        var drop = open.Skip(cfg.MaxOpenQuestions).Select(q => q.Id).ToHashSet();
        if (drop.Count == 0) return qs;
        return qs.Select(q => drop.Contains(q.Id) ? q with { Status = "dropped" } : q).ToList();
    }

    public const int SelfMax = 4000;

    /// <summary>自己記述・持ち主の地図の書き直し。空や長すぎるものは受け取らない</summary>
    public static string? AcceptSelf(JsonNode? text, int max = SelfMax)
    {
        if (JsLike.Str(text) is not { } t) return null;
        var s = JsLike.Trim(t);
        if (s.Length < 20 || s.Length > max) return null;
        return $"{s}\n";
    }

    /// <summary>この 1 歩で使ってよい額。0 なら歩かない</summary>
    public static double Allowance(Budget b, Config cfg) =>
        Math.Max(0, Math.Min(cfg.Budget.StepUsd, cfg.Budget.DailyUsd - b.SpentUsd));

    /// <summary>次のローカル時刻 0 時 (予算が戻る時刻)</summary>
    public static DateTimeOffset NextMidnight(DateTimeOffset now)
    {
        var tz = TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(now, tz);
        var midnight = local.Date.AddDays(1);
        return new DateTimeOffset(midnight, tz.GetUtcOffset(midnight));
    }

    private static string NormTitle(string t) => JsLike.Lower(JsLike.Spaces().Replace(JsLike.Nfkc(t), ""));

    /// <summary>
    /// 内省で出た改善案を受け取る。1 回 3 件まで、長さを切り、同じ題の案 (未処理) は数を足すだけにする。
    /// 見送った案と同じ題がまた出たら、もう一度開く
    /// </summary>
    public static ProposalsResult AcceptProposals(JsonNode? raw, IReadOnlyList<Proposal> existing, DateTimeOffset now)
    {
        var output = existing.Select(p => p with { }).ToList();
        var added = new List<string>();
        foreach (var r in JsLike.SliceList(JsLike.Arr(raw), 0, 3))
        {
            if (JsLike.Str(JsLike.Get(r, "title")) is not { } t || JsLike.Trim(t) == "") continue;
            var title = JsLike.Slice(JsLike.Trim(t), 0, 120);
            var why = JsLike.Slice(JsLike.Trim(JsLike.String(JsLike.Get(r, "why"))), 0, 2000);
            var idea = JsLike.Slice(JsLike.Trim(JsLike.String(JsLike.Get(r, "idea"))), 0, 2000);
            var same = output.FirstOrDefault(p => NormTitle(p.Title) == NormTitle(title) && p.Status != "filed");
            if (same is not null)
            {
                same.Count += 1;
                same.LastAt = Time.Iso(now);
                if (same.Status == "dismissed") same.Status = "open";
                if (why != "") same.Why = why;
                if (idea != "") same.Idea = idea;
                continue;
            }
            output.Add(new Proposal
            {
                Id = Store.NewId(),
                Title = title,
                Why = why,
                Idea = idea,
                Status = "open",
                Count = 1,
                CreatedAt = Time.Iso(now),
                LastAt = Time.Iso(now),
            });
            added.Add(title);
        }
        return new ProposalsResult(output, added);
    }

    /// <summary>内省の「次の一歩」。3 件まで、1 件 300 字まで</summary>
    public static List<string> AcceptIntentions(JsonNode? raw)
    {
        if (raw is not JsonArray a) return [];
        return a.Select(JsLike.Str).OfType<string>().Where(x => JsLike.Trim(x) != "").Take(3).Select(x => JsLike.Slice(JsLike.Trim(x), 0, 300)).ToList();
    }

    private static readonly Dictionary<string, string> DepthLabel = new()
    {
        ["abstract"] = "要旨だけ",
        ["full"] = "本文",
        ["methods"] = "方法の節まで",
        ["none"] = "読めなかった",
    };

    /// <summary>「無い」「分けられない」のような、資料に無いと言い切る言い方</summary>
    [GeneratedRegex("無い|書かれていない|見当たらない|示されていない|分けられない|報告されていない|載っていない|触れていない")]
    private static partial Regex Absence();

    /// <summary>
    /// 出典ごとに読めた深さを、ノートの末尾に付ける節にする。要旨だけ・読めなかった出典があるのに、本文で
    /// 「無い」と言い切っていたら注意書きを添える (Ashi の改善案、2026-10-05)
    /// </summary>
    public static ReadDepth ReadDepthSection(JsonNode? raw, string findings)
    {
        if (raw is not JsonArray a) return new ReadDepth("", 0);
        var rows = a
            .Select(x => (Source: JsLike.Str(JsLike.Get(x, "source")), Depth: JsLike.Str(JsLike.Get(x, "depth"))))
            .Where(x => x.Source is not null && JsLike.Trim(x.Source) != "" && x.Depth is not null && DepthLabel.ContainsKey(x.Depth))
            .Take(12)
            .ToList();
        if (rows.Count == 0) return new ReadDepth("", 0);
        var shallow = rows.Count(r => r.Depth is "abstract" or "none");
        var warn = shallow > 0 && Absence().IsMatch(findings)
            ? "\n\n> 足の注意: 要旨だけ・読めなかった出典がある。本文の「無い」「分けられない」は、読めた範囲での話かもしれない。"
            : "";
        var list = string.Join("\n", rows.Select(r => $"- {DepthLabel[r.Depth!]}: {JsLike.Slice(JsLike.Trim(r.Source!), 0, 200)}"));
        return new ReadDepth($"\n## 読めた深さ\n\n{list}{warn}\n", shallow);
    }

    /// <summary>探した場所。1 歩 10 件まで、1 件 200 字まで</summary>
    public static List<string> AcceptSearched(JsonNode? raw)
    {
        if (raw is not JsonArray a) return [];
        return a.Select(JsLike.Str).OfType<string>().Where(x => JsLike.Trim(x) != "").Take(10).Select(x => JsLike.Slice(JsLike.Trim(x), 0, 200)).ToList();
    }

    private const int BridgesMax = 30;

    /// <summary>橋の候補を足す。1 回 3 件まで、同じ見方は重ねず、古いものから捨てて 30 件に保つ</summary>
    public static void AddBridgeIdeas(Store store, JsonNode? raw, string? fromNoteId, DateTimeOffset now)
    {
        if (raw is not JsonArray a || a.Count == 0) return;
        var list = store.BridgeIdeas();
        var seen = list.Select(b => NormTitle(b.Idea)).ToHashSet();
        foreach (var r in a.Take(3))
        {
            if (JsLike.Str(JsLike.Get(r, "idea")) is not { } i || JsLike.Trim(i) == "") continue;
            var idea = JsLike.Slice(JsLike.Trim(i), 0, 400);
            if (seen.Contains(NormTitle(idea))) continue;
            seen.Add(NormTitle(idea));
            list.Add(new BridgeIdea
            {
                Id = Store.NewId(),
                FromNoteId = fromNoteId,
                ToTheme = NormalizeTheme(JsLike.Get(r, "to_theme")),
                Idea = idea,
                CreatedAt = Time.Iso(now),
            });
        }
        store.SaveBridgeIdeas(JsLike.SliceList(list, -BridgesMax));
    }

    [GeneratedRegex("^@")]
    private static partial Regex LeadingAt();

    /// <summary>持ち主の X のハンドル (足跡に登録した X のアカウント)</summary>
    public static List<string> OwnerHandles(Config cfg) =>
        cfg.Feeds.Where(f => f.Kind == "x").Select(f => LeadingAt().Replace(f.Target, "", 1)).ToList();
}
