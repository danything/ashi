using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>頭が出した新しい問い (形の確かめ前)。項目は頭の答えのまま (unknown)</summary>
public sealed record RawQuestion
{
    public JsonNode? Text { get; init; }
    public JsonNode? Theme { get; init; }
    public JsonNode? Interest { get; init; }
    public JsonNode? Importance { get; init; }
    public JsonNode? Feasibility { get; init; }
    public JsonNode? Track { get; init; }

    /// <summary>頭の答えの 1 つ (オブジェクトでなければ null。TS で r?.text が undefined になるもの)</summary>
    public static RawQuestion? From(JsonNode? n) => n is JsonObject o
        ? new RawQuestion
        {
            Text = o["text"],
            Theme = o["theme"],
            Interest = o["interest"],
            Importance = o["importance"],
            Feasibility = o["feasibility"],
            Track = o["track"],
        }
        : null;

    /// <summary>
    /// 頭の new_questions (unknown) を RawQuestion の並びに。track を渡せば上書きする (`{ ...q, track }`)。
    /// 配列でなければ空
    /// </summary>
    public static List<RawQuestion> ListOf(JsonNode? v, string? track = null) =>
        Js.Arr(v).Select(n =>
        {
            var o = n as JsonObject;
            return new RawQuestion
            {
                Text = o?["text"]?.DeepClone(),
                Theme = o?["theme"]?.DeepClone(),
                Interest = o?["interest"]?.DeepClone(),
                Importance = o?["importance"]?.DeepClone(),
                Feasibility = o?["feasibility"]?.DeepClone(),
                Track = track is not null ? JsonValue.Create(track) : o?["track"]?.DeepClone(),
            };
        }).ToList();
}

/// <summary>問いの出どころ (source / via)</summary>
public sealed record QuestionFrom(string Source, string? Via = null);

/// <summary>統合を当てた結果</summary>
public sealed record MergeResult(List<Question> Questions, int Merged, int Renamed, Dictionary<string, string> Renames);

/// <summary>
/// ガードレール。頭が何を言っても、ここを通したものだけが状態に残る。
/// 頭の判断よりこちらが常に勝つ。(guard.ts)
/// </summary>
public static partial class Guard
{
    /// <summary>頭の数値の見立てを 0〜1 に。数でなければ真ん中</summary>
    public static double Unit(JsonNode? v) => Js.FiniteNum(v) is { } d ? Math.Min(1, Math.Max(0, d)) : 0.5;

    /// <summary>休む時間 (分) を設定の範囲に丸める。頭が何も言わなければ下限</summary>
    public static double ClampSleep(JsonNode? minutes, Config cfg)
    {
        var m = Js.FiniteNum(minutes) ?? cfg.Sleep.MinMinutes;
        return Math.Min(cfg.Sleep.MaxMinutes, Math.Max(cfg.Sleep.MinMinutes, Js.Round(m)));
    }

    /// <summary>テーマは短い名前に揃える (表記ゆれで連続の制限をすり抜けないよう、空白と大文字小文字を畳む)</summary>
    public static string NormalizeTheme(JsonNode? t)
    {
        var s = Js.Str(t) is { } str
            ? Js.Lower(Js.Spaces().Replace(Js.Trim(Js.Nfkc(str)), " "))
            : "";
        var cut = Js.Slice(s, 0, 40);
        return cut != "" ? cut : "その他";
    }

    /// <summary>NormalizeTheme の文字の形</summary>
    public static string NormalizeTheme(string? t) => NormalizeTheme(t is null ? null : JsonValue.Create(t));

    private static string NormalizeText(string t) => Js.Lower(Js.Spaces().Replace(Js.Nfkc(t), ""));

    [GeneratedRegex(@"[\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff\p{P}\p{S}]")]
    private static partial Regex SpacePunctSymbol();

    /// <summary>日本語の短い文の近さ。文字 bigram の Jaccard 係数 (記号と空白は除く)</summary>
    public static HashSet<string> Bigrams(string text)
    {
        var t = Js.Lower(SpacePunctSymbol().Replace(Js.Nfkc(text), ""));
        var output = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < t.Length - 1; i++) output.Add(t.Substring(i, 2));
        return output;
    }

    /// <summary>Bigrams を入れた順に並べたもの (TS の [...bigrams(x)])</summary>
    private static List<string> BigramList(string text)
    {
        var t = Js.Lower(SpacePunctSymbol().Replace(Js.Nfkc(text), ""));
        var output = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < t.Length - 1; i++)
        {
            var g = t.Substring(i, 2);
            if (seen.Add(g)) output.Add(g);
        }
        return output;
    }

    public static double Jaccard(IReadOnlySet<string> a, IReadOnlySet<string> b)
    {
        var n = 0;
        foreach (var x in a)
            if (b.Contains(x)) n++;
        var d = a.Count + b.Count - n;
        return (double)n / (d == 0 ? 1 : d);
    }

    /// <summary>これ以上近ければ、ほぼ同じ問いとして受け取らない (2026-09-25 の実際の問いで測った)</summary>
    public const double NearDuplicate = 0.45;
    public const double Similar = 0.25;

    private static Dictionary<string, T> MapBy<T>(IEnumerable<T> xs, Func<T, string> key)
    {
        var m = new Dictionary<string, T>();
        foreach (var x in xs) m[key(x)] = x;
        return m;
    }

    /// <summary>頭の答え (JSON の配列) をそのまま受け取る形</summary>
    public static List<Question> AcceptNewQuestions(
        JsonNode? raw, List<Question> existing, Config cfg, string? parentId, DateTimeOffset now, QuestionFrom? from = null) =>
        AcceptNewQuestions(raw is JsonArray a ? a.Select(RawQuestion.From).ToList() : null, existing, cfg, parentId, now, from);

    /// <summary>
    /// 頭が出した新しい問いのうち、形が正しく、重複しないものを上限まで。
    /// - 文字がほぼ同じ問い (NEAR_DUPLICATE 以上) は受け取らず、既存の問いの echoes を足す。
    ///   比べる相手は開いた問い・統合で手放した問い (統合先の echoes を足す)・答えた問い・棚の問い
    /// - テーマの開いた問いが maxOpenPerTheme に達していたら受け取らない。見たことのないテーマ名でも、
    ///   近い (SIMILAR 以上の) 開いた問いがあれば、そのテーマの問いとして数えて名前も揃える
    /// </summary>
    public static List<Question> AcceptNewQuestions(
        IReadOnlyList<RawQuestion?>? raw, List<Question> existing, Config cfg, string? parentId, DateTimeOffset now, QuestionFrom? from = null)
    {
        var seen = existing.Select(q => NormalizeText(q.Text)).ToHashSet(StringComparer.Ordinal);
        var byId = MapBy(existing, q => q.Id);
        var open = existing.Where(q => q.Status == "open").ToList();
        var grams = open.Select(q => (Q: q, G: Bigrams(q.Text))).ToList();
        var closed = existing
            .Where(q => q.Status == "answered" || q.Status == "parked" || (q.Status == "dropped" && !string.IsNullOrEmpty(q.MergedInto)))
            .Select(q => (Q: q, G: Bigrams(q.Text)))
            .ToList();
        var perTheme = new Dictionary<string, int>();
        foreach (var q in open) perTheme[q.Theme] = perTheme.GetValueOrDefault(q.Theme) + 1;
        var output = new List<Question>();
        foreach (var r in raw ?? [])
        {
            if (output.Count >= cfg.MaxNewQuestions) break;
            if (Js.Str(r?.Text) is not { } rawText) continue;
            var text = Js.Slice(Js.Trim(rawText), 0, 300);
            var key = NormalizeText(text);
            if (key == "" || seen.Contains(key)) continue;
            var g = Bigrams(text);
            var twin = grams.FirstOrDefault(x => Jaccard(g, x.G) >= NearDuplicate);
            if (twin.Q is null) twin = closed.FirstOrDefault(x => Jaccard(g, x.G) >= NearDuplicate);
            if (twin.Q is not null)
            {
                // 同じ問いがまた出た。受け取らず、数だけ足す。統合で手放した問いなら統合先に
                var into = MergedTarget(twin.Q, byId);
                into.Echoes = (into.Echoes ?? 0) + 1;
                continue;
            }
            var theme = NormalizeTheme(r!.Theme);
            if (!perTheme.ContainsKey(theme))
            {
                var near = grams
                    .Select(x => (X: x, V: Jaccard(g, x.G)))
                    .Where(o => o.V >= Similar && o.X.Q.Status == "open")
                    .OrderByDescending(o => o.V)
                    .FirstOrDefault();
                if (near.X.Q is not null) theme = near.X.Q.Theme;
            }
            if (cfg.MaxOpenPerTheme != 0 && perTheme.GetValueOrDefault(theme) >= cfg.MaxOpenPerTheme) continue;
            seen.Add(key);
            perTheme[theme] = perTheme.GetValueOrDefault(theme) + 1;
            var q = new Question
            {
                Id = Store.NewId(),
                Text = text,
                Theme = theme,
                Track = Js.Str(r.Track) == "owner" ? "owner" : "self",
                Interest = Unit(r.Interest),
                Importance = Unit(r.Importance),
                Feasibility = Unit(r.Feasibility),
                Status = "open",
                Visits = 0,
                CreatedAt = Time.Iso(now),
                ParentId = parentId,
            };
            if (from is not null)
            {
                q.Source = from.Source;
                if (!string.IsNullOrEmpty(from.Via)) q.Via = from.Via;
            }
            grams.Add((q, g));
            output.Add(q);
        }
        return output;
    }

    /// <summary>前提が変わった問いの書き直し。空・元のまま・ほかの問いとほぼ同じなら受け取らない</summary>
    public static string? AcceptRewrite(JsonNode? raw, Question q, IReadOnlyList<Question> qs)
    {
        if (Js.Str(raw) is not { } s) return null;
        var text = Js.Slice(Js.Trim(s), 0, 300);
        var key = NormalizeText(text);
        if (key == "" || key == NormalizeText(q.Text)) return null;
        var g = Bigrams(text);
        var twin = qs.Any(x => x.Id != q.Id && x.Status != "dropped" && Jaccard(g, Bigrams(x.Text)) >= NearDuplicate);
        return twin ? null : text;
    }

    /// <summary>統合で手放した問いの行き先をたどる (統合先がさらに統合されていることがある)</summary>
    private static Question MergedTarget(Question q, Dictionary<string, Question> byId)
    {
        var cur = q;
        var visited = new HashSet<string>();
        while (!string.IsNullOrEmpty(cur.MergedInto) && !visited.Contains(cur.Id))
        {
            visited.Add(cur.Id);
            if (!byId.TryGetValue(cur.MergedInto, out var next)) break;
            cur = next;
        }
        return cur;
    }

    /// <summary>近い問いの組 (統合の候補)。同じ系統の開いた問いで、SIMILAR 以上。近い順</summary>
    public static List<(Question A, Question B, double V)> SimilarPairs(IReadOnlyList<Question> qs, int limit = 12)
    {
        var open = qs.Where(q => q.Status == "open").Select(q => (Q: q, G: Bigrams(q.Text))).ToList();
        var pairs = new List<(Question, Question, double)>();
        for (var i = 0; i < open.Count; i++)
        {
            for (var j = i + 1; j < open.Count; j++)
            {
                var a = open[i];
                var b = open[j];
                if (a.Q.Track != b.Q.Track) continue;
                var v = Jaccard(a.G, b.G);
                if (v >= Similar) pairs.Add((a.Q, b.Q, v));
            }
        }
        return pairs.OrderByDescending(x => x.Item3).Take(limit).ToList();
    }

    /// <summary>固有名として数えない、大文字で始まる一般語</summary>
    private static readonly HashSet<string> NotNames =
    [
        "The", "This", "That", "And", "For", "With", "From", "Not", "Journal", "Research", "Review", "Science",
        "Nature", "University", "Press", "Proceedings", "GitHub", "OpenAlex", "Europe", "PMC",
    ];

    [GeneratedRegex("(?<![A-Za-z0-9_])[A-Z][A-Za-z\u00c0-\u024f'-]{2,}" + Js.B)]
    private static partial Regex CapitalWord();

    [GeneratedRegex("[『「]([^』」]{3,40})[』」]")]
    private static partial Regex BracketTitle();

    /// <summary>
    /// 問いの文から固有名らしい語を拾う: 大文字で始まる 3 字以上のローマ字の語と、『』「」で括った 3 字以上の題。
    /// 一般語 (NOT_NAMES) は外す。入れた順
    /// </summary>
    public static List<string> ProperNames(string text)
    {
        var output = new List<string>();
        void Add(string s)
        {
            if (!output.Contains(s)) output.Add(s);
        }
        foreach (Match m in CapitalWord().Matches(text))
            if (!NotNames.Contains(m.Value) && m.Value != m.Value.ToUpperInvariant()) Add(m.Value);
        foreach (Match m in BracketTitle().Matches(text))
            if (m.Groups[1].Value != "") Add(m.Groups[1].Value);
        return output;
    }

    /// <summary>
    /// 開いた確かめの問い (借り) と、同じ固有名を含むほかの開いた問いの組。文字の近い組 (SIMILAR 以上) は除く
    /// (5affddd8、Ashi の改善案、2026-11-21)
    /// </summary>
    public static List<(Question A, Question B, string Name)> NamePairs(IReadOnlyList<Question> qs, int limit = 8)
    {
        var open = qs.Where(q => q.Status == "open").Select(q => (Q: q, Names: ProperNames(q.Text), G: Bigrams(q.Text))).ToList();
        var pairs = new List<(Question, Question, string)>();
        foreach (var a in open)
        {
            if (a.Q.Verify != true || a.Names.Count == 0) continue;
            foreach (var b in open)
            {
                if (b.Q.Id == a.Q.Id) continue;
                // 確かめどうしの組は 1 度だけ
                if (b.Q.Verify == true && Js.Lt(b.Q.Id, a.Q.Id)) continue;
                var shared = a.Names.FirstOrDefault(n => b.Names.Contains(n));
                if (shared is null) continue;
                if (Jaccard(a.G, b.G) >= Similar) continue;
                pairs.Add((a.Q, b.Q, shared));
            }
        }
        return pairs.Take(limit).ToList();
    }

    /// <summary>
    /// 内省で頭が決めた統合を、足が状態に当てる。keep と drop は開いた問いの ID でなければ無視する。
    /// drop は手放し (mergedInto に keep)、keep のテーマを揃える。themes はテーマの名前をまとめて付け替える
    /// </summary>
    public static MergeResult ApplyMerges(IReadOnlyList<Question> qs, JsonNode? merges, JsonNode? themes)
    {
        var byId = new Dictionary<string, Question>();
        foreach (var q in qs) byId[q.Id] = q with { };
        var renames = new Dictionary<string, string>();
        var merged = 0;
        var renamed = 0;
        foreach (var m in Js.SliceList(Js.Arr(merges), 0, 10))
        {
            var keep = Js.Str(Js.Get(m, "keep")) is { } k && byId.TryGetValue(k, out var kq) ? kq : null;
            if (keep is null) continue;
            if (keep.Status != "open") continue;
            foreach (var id in Js.SliceList(Js.Arr(Js.Get(m, "drop")), 0, 20))
            {
                var d = Js.Str(id) is { } did && byId.TryGetValue(did, out var dq) ? dq : null;
                if (d is null || d.Id == keep.Id || d.Status != "open") continue;
                d.Status = "dropped";
                d.MergedInto = keep.Id;
                keep.Echoes = (keep.Echoes ?? 0) + 1 + (d.Echoes ?? 0);
                merged++;
            }
            if (Js.Str(Js.Get(m, "theme")) is { } th && Js.Trim(th) != "") keep.Theme = NormalizeTheme(th);
        }
        foreach (var t in Js.SliceList(Js.Arr(themes), 0, 10))
        {
            if (Js.Str(Js.Get(t, "to")) is not { } toRaw || Js.Trim(toRaw) == "" || Js.Get(t, "from") is not JsonArray fromArr)
                continue;
            var to = NormalizeTheme(toRaw);
            var from = fromArr.Select(Js.Str).OfType<string>().Select(NormalizeTheme).Distinct().ToList();
            foreach (var f in from)
                if (f != to) renames[f] = to;
            foreach (var q in byId.Values)
            {
                if (q.Status == "open" && from.Contains(q.Theme) && q.Theme != to)
                {
                    q.Theme = to;
                    renamed++;
                }
            }
        }
        return new MergeResult(qs.Select(q => byId.TryGetValue(q.Id, out var x) ? x : q).ToList(), merged, renamed, renames);
    }

    /// <summary>
    /// 個性 (self) の開いた問いのうち、持ち主から生まれたものの割合。親をたどり、途中に先回り (owner) の問いが
    /// あるか、根が持ち主の地図・持ち主との対話・X での持ち主との会話なら「持ち主から」
    /// </summary>
    public static (int FromOwner, int Known, int Total) OwnerPull(IReadOnlyList<Question> qs, IEnumerable<string> ownerHandles)
    {
        var byId = MapBy(qs, q => q.Id);
        var handles = ownerHandles.Select(Js.Lower).ToHashSet();
        var self = qs.Where(q => q.Status == "open" && q.Track == "self").ToList();
        var fromOwner = 0;
        var known = 0;
        foreach (var q in self)
        {
            var r = Lineage(q, byId, handles);
            if (r == "unknown") continue;
            known++;
            if (r == "owner") fromOwner++;
        }
        return (fromOwner, known, self.Count);
    }

    /// <summary>
    /// よそ者から来た問いが、どこに着地したか (home: 持ち主由来のテーマ / own: 前からの自分のテーマ)。
    /// 確かめの借り (verify) は着地に数えず、本数だけ別に返す (Ashi の改善案、2026-11-10)
    /// </summary>
    public static (int Home, int Own, int Total, int Verify) StrangerLanding(IReadOnlyList<Question> qs, IEnumerable<string> ownerHandles)
    {
        var byId = MapBy(qs, q => q.Id);
        var handles = ownerHandles.Select(Js.Lower).ToHashSet();
        var rooted = qs
            .Where(q => q.Source != "stranger" && string.IsNullOrEmpty(q.MergedInto)
                && (q.Track == "owner" || Lineage(q, byId, handles) == "owner"))
            .Select(q => q.Theme)
            .ToHashSet();
        // テーマごとに、よそ者以外の self の問いがいちばん早く現れた時刻
        var selfSince = new Dictionary<string, string>();
        foreach (var q in qs)
        {
            if (q.Source == "stranger" || q.Track != "self" || !string.IsNullOrEmpty(q.MergedInto)) continue;
            if (!selfSince.TryGetValue(q.Theme, out var had) || had == "" || Js.Lt(q.CreatedAt, had)) selfSince[q.Theme] = q.CreatedAt;
        }
        var all = qs.Where(q => q.Source == "stranger" && string.IsNullOrEmpty(q.MergedInto)).ToList();
        var s = all.Where(q => q.Verify != true).ToList();
        var home = 0;
        var own = 0;
        foreach (var q in s)
        {
            if (rooted.Contains(q.Theme)) home++;
            else if (selfSince.TryGetValue(q.Theme, out var since) && since != "" && Js.Lt(since, q.CreatedAt)) own++;
        }
        return (home, own, s.Count, all.Count - s.Count);
    }

    /// <summary>自己記述を渡さずに歩いた個性のノートと、渡して歩いた個性のノートを数件ずつ (新しい順)</summary>
    public static (List<Note> Blind, List<Note> Sighted) BlindComparison(IReadOnlyList<Note> notes, IReadOnlyList<Question> qs, int n = 4)
    {
        var track = new Dictionary<string, string>();
        foreach (var q in qs) track[q.Id] = q.Track;
        var self = notes.Where(x => track.GetValueOrDefault(x.QuestionId) == "self").ToList();
        List<Note> Last(IEnumerable<Note> xs)
        {
            var l = Js.SliceList(xs.ToList(), -n);
            if (n == 0) l = [.. xs];
            l.Reverse();
            return l;
        }
        return (Last(self.Where(x => x.Blind == true)), Last(self.Where(x => x.Blind != true)));
    }

    /// <summary>ぼかし (手探り) の言い方と、言い切りの言い方</summary>
    private static readonly string[] Hedges =
        ["らしい", "と思う", "かもしれない", "たぶん", "おそらく", "ようだ", "ように見える", "だろう", "気がする", "はず", "のではないか", "可能性"];

    private static readonly string[] Asserts = ["必ず", "決して", "明らかに", "違いない", "間違いなく", "確かに", "常に"];

    private static int CountWords(string text, IEnumerable<string> words) => words.Sum(w => Js.CountOf(text, w));

    [GeneratedRegex("[。!?\n]")]
    private static partial Regex SentenceEnd();

    /// <summary>自己記述の 1 版のぼかしと言い切りの数 (Ashi の改善案、2026-09-26)</summary>
    public static (int Sentences, int Hedges, int Asserts) HedgeStats(string text)
    {
        var sentences = SentenceEnd().Split(text).Count(x => Js.Trim(x).Length > 4);
        return (sentences, CountWords(text, Hedges), CountWords(text, Asserts));
    }

    public sealed record SelfVersionStats(string At, int Sentences, int Hedges, int Asserts);

    /// <summary>自己記述の版から、最初の版と、直近 12 版のぼかし・言い切りの数 (古い順)</summary>
    public static (SelfVersion? First, List<SelfVersionStats> Versions) SelfEvolution(IReadOnlyList<SelfVersion> history) =>
        (history.Count > 0 ? history[0] : null,
         Js.SliceList(history, -12).Select(v =>
         {
             var (s, h, a) = HedgeStats(v.Text);
             return new SelfVersionStats(v.At, s, h, a);
         }).ToList());

    /// <summary>内省で頭が挙げた、自分の型の言葉や短い句。8 個まで、1 個 40 字まで</summary>
    public static List<string> AcceptPatterns(JsonNode? v)
    {
        if (v is not JsonArray a) return [];
        return a.Select(Js.Str).OfType<string>()
            .Where(x => Js.Trim(x) != "")
            .Select(x => Js.Slice(Js.Trim(x), 0, 40))
            .Distinct()
            .Take(8)
            .ToList();
    }

    /// <summary>よそ者との会話で、自分の型の言葉が Ashi の最初の返事に出たか、相手がそれより先に言ったか</summary>
    public static List<PatternHit> PatternHits(IReadOnlyList<DialogueTurn> turns, IEnumerable<string> patterns)
    {
        var first = -1;
        for (var i = 0; i < turns.Count; i++)
            if (turns[i].By == "ashi") { first = i; break; }
        if (first < 0) return [];
        var before = string.Join("\n", turns.Take(first).Where(t => t.By == "stranger").Select(t => t.Text));
        var reply = turns[first].Text;
        return patterns
            .Select(word => new PatternHit { Word = word, FirstReply = reply.Contains(word, StringComparison.Ordinal), StrangerFirst = before.Contains(word, StringComparison.Ordinal) })
            .Where(p => p.FirstReply)
            .ToList();
    }

    /// <summary>よそ者との会話の Ashi の返事ごとに、自分の型の言葉が何回出たか。出なかった返事は入れない</summary>
    public static List<ReplyPatterns> PatternsByReply(IReadOnlyList<DialogueTurn> turns, IEnumerable<string> patterns)
    {
        var words = patterns.Where(w => Js.Trim(w) != "").Distinct().ToList();
        return turns
            .Where(t => t.By == "ashi")
            .Select((t, i) => new ReplyPatterns
            {
                Reply = i + 1,
                Hits = words.Select(word => new WordCount { Word = word, Count = Js.CountOf(t.Text, word) }).Where(h => h.Count > 0).ToList(),
            })
            .Where(r => r.Hits.Count > 0)
            .ToList();
    }

    /// <summary>文の中の問い ID (8 桁の 16 進)</summary>
    public static List<string> QuestionIds(string s) => Js.HexId().Matches(s).Select(m => m.Value).ToList();

    /// <summary>
    /// 次の一歩の中の 8 桁の ID を確かめる。ノートの ID なら元の問いの ID に置き換え、どちらでもなければ
    /// その場で印を付ける (Ashi の改善案、2026-09-27)
    /// </summary>
    public static List<string> NormalizeIntentions(IReadOnlyList<string> intentions, IReadOnlyList<Note> notes, IReadOnlyList<Question> qs)
    {
        var questionIds = qs.Select(q => q.Id).ToHashSet();
        var noteQuestion = MapBy(notes, n => n.Id);
        return intentions.Select(text =>
        {
            var unknown = new List<string>();
            var fix = Js.HexId().Replace(text, m =>
            {
                var id = m.Value;
                if (questionIds.Contains(id)) return id;
                var qid = noteQuestion.TryGetValue(id, out var n) ? n.QuestionId : null;
                // ノートの ID は残さない (残すと照合でまた「一覧に無い」と数える)
                if (!string.IsNullOrEmpty(qid)) return $"{qid}(ノートの ID を、その問いの ID に置き換えた)";
                unknown.Add(id);
                return id;
            });
            return unknown.Count > 0 ? $"{fix} ※{string.Join("・", unknown)} は問いの ID ではないので、足は照合できない" : fix;
        }).ToList();
    }
}
