using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

public sealed record CitationVariant(string Label, List<string> NoteIds);

public sealed record CitationConflict
{
    /// <summary>「Kim・Goodman」「Zorn ら」「Goodman」など</summary>
    public required string Authors { get; init; }
    /// <summary>year / status</summary>
    public required string Kind { get; init; }
    /// <summary>年か状態ごとの、それを書いたノート</summary>
    public required List<CitationVariant> Variants { get; init; }
}

/// <summary>ノートの ID と、題・要約・本文をつないだ文</summary>
public sealed record NoteText(string Id, string Text);

/// <summary>
/// 同じ著者の論文を、ノートごとに違う年や査読の状態で書いているものを候補として出す (citations.ts)。
/// 著者名の一致だけなので、別の論文のこともある。どれが正しいか、同じ論文かを決めるのは頭
/// </summary>
public static partial class Citations
{
    /// <summary>年の差がこれより大きいものは、同じ著者の別の論文とみなして出さない</summary>
    private const int MaxGap = 3;
    private const int MaxConflicts = 8;

    // 著者 (1〜2 人、「ら」「et al.」付き) のあと、句点や改行を挟まず 25 字以内に年。
    // \s と \b は JS の範囲 (JsLike.Ws・単語の字は ASCII だけ) に揃える
    [GeneratedRegex(
        "([A-Z][a-z][A-Za-z'’-]+)(?:," + JsLike.Ws + "*[A-Z]\\.(?:" + JsLike.Ws + "*[A-Z]\\.)*)?(?:" + JsLike.Ws + "*(?:と|・|&|and|,)" + JsLike.Ws +
        "*([A-Z][a-z][A-Za-z'’-]+))?(" + JsLike.Ws + "*(?:ら|et al\\.?))?[^。\n]{0,25}?(?<![A-Za-z0-9_])((?:19|20)[0-9]{2})(?![A-Za-z0-9_])")]
    private static partial Regex Cite();

    [GeneratedRegex("査読前|未査読|プレプリント|preprint|working paper", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Unreviewed();

    [GeneratedRegex("採録|掲載(?:され|済)|出版され|forthcoming|accepted|published|advance article", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Published();

    [GeneratedRegex(@"https?://[^\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff]+")]
    private static partial Regex Url();

    [GeneratedRegex("(?<![A-Za-z0-9_])[A-Z][a-z][A-Za-z'’-]+" + JsLike.B)]
    private static partial Regex Name();

    [GeneratedRegex("・| ら")]
    private static partial Regex AuthorSep();

    /// <summary>誌名・機関名・題によく出る一般語 (Ashi の改善案、2026-10-10・10-22)</summary>
    private static readonly HashSet<string> Generic =
    [
        .. ("Research Journal Journals Proceedings Review Reviews Science Sciences Nature Studies Study " +
            "Psychology Psychological Letters Bulletin Quarterly Annual Annals Press University Society " +
            "Association Conference Findings Working Paper Papers Advances Trends Frontiers Communications " +
            "International National American European Japanese Institute Center Centre Department " +
            "Report Reports Medicine Medical Health Economics Economic Management Marketing Consumer " +
            "Behavior Behaviour Social Cognitive Experimental Applied Computational Language Linguistics " +
            "Transactions Archives Handbook Encyclopedia Library Online Open Data Survey Analysis " +
            // 文頭の冠詞・代名詞・接続の語 (Ashi の改善案、2026-10-22)
            "The This That These Those There Their They Its And But For From With When Where While " +
            "After Before Since Also See Table Figure Fig Section Chapter Version Edition Vol").Split(' '),
    ];

    /// <summary>入れた順を保つ (JS の Map / Set と同じ)</summary>
    private sealed class Seen : Dictionary<string, Dictionary<string, List<string>>>
    {
        public void Add(string key, string label, string noteId)
        {
            if (!TryGetValue(key, out var byLabel)) this[key] = byLabel = [];
            if (!byLabel.TryGetValue(label, out var ids)) byLabel[label] = ids = [];
            if (!ids.Contains(noteId)) ids.Add(noteId);
        }
    }

    public static List<CitationConflict> CitationConflicts(IReadOnlyList<NoteText> notes)
    {
        var years = new Seen();
        var statuses = new Seen();
        // URL の中の英単語 (題名の一部など) を著者と取り違えないよう、先に外す
        var texts = notes.Select(n => (n.Id, Lines: Url().Replace(n.Text, " ").Split('\n'))).ToList();
        // どこかで「著者 年」の形で出た名前だけを著者とみなす
        var authors = new HashSet<string>();
        foreach (var n in texts)
            foreach (var line in n.Lines)
                foreach (Match m in Cite().Matches(line))
                {
                    if (m.Groups[1].Success && m.Groups[4].Success && !Generic.Contains(m.Groups[1].Value)) authors.Add(m.Groups[1].Value);
                    if (m.Groups[2].Success && m.Groups[4].Success && !Generic.Contains(m.Groups[2].Value)) authors.Add(m.Groups[2].Value);
                }
        foreach (var n in texts)
        {
            // 1 本のノートが同じ著者の複数の年を挙げているなら、別々の論文を並べている
            var mine = new Dictionary<string, List<string>>();
            foreach (var line in n.Lines)
            {
                foreach (Match m in Cite().Matches(line))
                {
                    var a = m.Groups[1].Success ? m.Groups[1].Value : "";
                    var b = m.Groups[2].Success ? m.Groups[2].Value : "";
                    var etal = m.Groups[3].Success ? m.Groups[3].Value : "";
                    var y = m.Groups[4].Success ? m.Groups[4].Value : "";
                    if (a == "" || y == "" || Generic.Contains(a) || (b != "" && Generic.Contains(b))) continue;
                    var key = b != "" ? $"{a}・{b}" : etal != "" ? $"{a} ら" : a;
                    if (!mine.TryGetValue(key, out var ys)) mine[key] = ys = [];
                    if (!ys.Contains(y)) ys.Add(y);
                }
                // 査読の状態は、著者と同じ段落に書かれた語で見る (1 人ずつ。組の書き方が揺れるため)
                var names = new List<string>();
                foreach (Match w in Name().Matches(line))
                    if (authors.Contains(w.Value) && !names.Contains(w.Value)) names.Add(w.Value);
                // 両方あるのは「査読前と書いたが、いまは採録」のような書き直しなので、後の状態で数える
                var published = Published().IsMatch(line);
                if (!published && !Unreviewed().IsMatch(line)) continue;
                foreach (var name in names) statuses.Add(name, published ? "採録・出版" : "査読前", n.Id);
            }
            // 年は 2 人の組だけで見る (実際のノート 89 本で 9 件、ほぼすべて別の論文だった)
            foreach (var (key, ys) in mine)
                if (key.Contains('・', StringComparison.Ordinal) && ys.Count == 1)
                    foreach (var y in ys) years.Add(key, y, n.Id);
        }

        var output = new List<CitationConflict>();
        foreach (var (who, byYear) in years)
        {
            var ys = byYear.Keys.Select(k => int.Parse(k, CultureInfo.InvariantCulture)).Order().ToList();
            if (ys.Count == 0) continue;
            var first = ys[0];
            var last = ys[^1];
            if (ys.Count < 2 || last - first > MaxGap) continue;
            output.Add(new CitationConflict
            {
                Authors = who,
                Kind = "year",
                Variants = ys.Select(y =>
                {
                    var label = y.ToString(CultureInfo.InvariantCulture);
                    return new CitationVariant(label, byYear.TryGetValue(label, out var ids) ? [.. ids] : []);
                }).ToList(),
            });
        }
        foreach (var (author, byStatus) in statuses)
        {
            if (!byStatus.TryGetValue("査読前", out var pre) || !byStatus.TryGetValue("採録・出版", out var pub)) continue;
            // 同じノートの中で書き直しているなら、そのノートは採録の側で数える
            var onlyPre = pre.Where(id => !pub.Contains(id)).ToList();
            if (onlyPre.Count == 0) continue;
            // 年の食い違いと同じ著者なら、そちらに任せる
            if (output.Any(c => AuthorSep().Split(c.Authors).Contains(author))) continue;
            output.Add(new CitationConflict
            {
                Authors = author,
                Kind = "status",
                Variants = [new CitationVariant("査読前", onlyPre), new CitationVariant("採録・出版", [.. pub])],
            });
        }
        return output.Take(MaxConflicts).ToList();
    }

    /// <summary>状態のノート (題・要約・本文) から拾う</summary>
    public static List<CitationConflict> NoteCitationConflicts(Store store) =>
        CitationConflicts(store.Notes().Select(n => new NoteText(n.Id, $"{n.Title}\n{n.Summary}\n{store.NoteBody(n.Id) ?? ""}")).ToList());

    /// <summary>食い違いがこの回数の内省で続けて出たら、確かめの問いを積む</summary>
    public const int ConflictStreak = 2;

    public static string ConflictKey(CitationConflict c) => $"{c.Kind}:{c.Authors}";

    /// <summary>足が積む確かめの問いの書き出し (答えが出たかを探すのにも使う)</summary>
    private static string CheckLead(CitationConflict c) =>
        $"{c.Authors} の論文の{(c.Kind == "year" ? "年" : "査読の状態")}が、ノートで食い違っている";

    /// <summary>
    /// 足が積んだ確かめの問いが閉じた (答えが出た・手放した) 食い違いと、内省の conflicts_settled で決着した
    /// ものを外す (Ashi の改善案、2026-10-10)
    /// </summary>
    public static List<CitationConflict> UnsettledConflicts(
        IReadOnlyList<CitationConflict> conflicts, IReadOnlyList<Question> qs, IReadOnlyDictionary<string, SettledConflict>? settled = null)
    {
        settled ??= new Dictionary<string, SettledConflict>();
        return conflicts.Where(c =>
        {
            if (settled.TryGetValue(ConflictKey(c), out var s) && s is not null) return false;
            var lead = CheckLead(c);
            var check = qs.FirstOrDefault(q => q.Via == "citations" && q.Text.StartsWith(lead, StringComparison.Ordinal));
            return check is null || check.Status == "open";
        }).ToList();
    }

    /// <summary>
    /// 内省で見せた食い違いを数え、CONFLICT_STREAK 回続いたら、どれが正しいかを確かめる問いを 1 本積む
    /// (同じ食い違いでは 1 回だけ。Ashi の改善案、2026-10-07)。食い違いが消えたら数え直す
    /// </summary>
    public static List<string> TrackConflicts(Store store, IReadOnlyList<CitationConflict> conflicts, DateTimeOffset now)
    {
        var prev = store.Walk().CitationStreaks ?? [];
        var next = new Dictionary<string, int>();
        var due = new List<CitationConflict>();
        foreach (var c in conflicts)
        {
            var k = ConflictKey(c);
            var p = prev.GetValueOrDefault(k);
            // -1 は積んだ印
            next[k] = p < 0 ? p : p + 1;
            if (next[k] >= ConflictStreak) due.Add(c);
        }
        static string Text(CitationConflict c) =>
            $"{CheckLead(c)}({string.Join(" / ", c.Variants.Select(v => $"{v.Label}: {string.Join("、", v.NoteIds)}"))})。どれが正しいか";
        var added = new List<string>();
        if (due.Count > 0)
        {
            var cfg = store.Config();
            store.UpdateQuestions(qs =>
            {
                var got = Guard.AcceptNewQuestions(
                    due.Select(c => (RawQuestion?)new RawQuestion
                    {
                        Text = Text(c),
                        Theme = Select.VerifyTheme,
                        Track = "self",
                        Interest = 0.6,
                        Importance = 0.8,
                        Feasibility = 0.8,
                    }).ToList(),
                    qs,
                    cfg with { MaxNewQuestions = due.Count },
                    null,
                    now,
                    new QuestionFrom("explore", "citations")).Select(q => q with { Verify = true }).ToList();
                added = got.Select(q => q.Text).ToList();
                return Guard.TrimOpenQuestions([.. qs, .. got], cfg);
            });
            // 積めたものにだけ印を付ける (テーマの枠で受け取られなければ、次の内省でまた積もうとする)
            foreach (var c in due)
                if (added.Contains(Text(c))) next[ConflictKey(c)] = -1;
            if (added.Count > 0)
                store.Log("citation-checks", new JsonObject { ["added"] = new JsonArray([.. added.Select(a => (JsonNode)a)]) });
        }
        var w = store.Walk();
        w.CitationStreaks = next;
        store.SaveWalk(w);
        return added;
    }
}
