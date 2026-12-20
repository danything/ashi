using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>
/// 1 回分の基準線 (baseline.ts の interface Baseline)。クラスの Baseline と名前がぶつかるので BaselineRun。
/// At は log.jsonl から読んだときだけ (recentBaselines の Baseline &amp; { at })
/// </summary>
public sealed record BaselineRun
{
    public List<string> Patterns { get; init; } = [];
    public Tally External { get; init; } = new();
    public Tally Blind { get; init; } = new();
    public Tally Mine { get; init; } = new();
    /// <summary>開いた個性の問いの文</summary>
    public Tally? Questions { get; init; }
    /// <summary>対照のノートの元の問いの文</summary>
    public Tally? BlindQuestions { get; init; }
    /// <summary>対照のノートのうち、元の問いが型に当たらなかったものだけ</summary>
    public Tally? BlindClean { get; init; }
    public string? At { get; init; }
}

public sealed record BaselineMeasured(BaselineRun Baseline, Usage Usage);

/// <summary>
/// 自分の「型」の当たり率の基準線を測る (baseline.ts)。1 日 1 回、内省の前に、自己記述を渡して書いた個性の
/// ノート (mine)・渡さずに書いた個性のノート (blind)・外の文章 (external) と、開いた個性の問いの文
/// (questions)・対照のノートの元の問いの文 (blindQuestions) を、どれか分からないように混ぜて、自己記述を
/// 渡さない頭に「この型が当てはまるか」だけを判定させる
/// </summary>
public static class Baseline
{
    private const int PerSide = 4;
    /// <summary>混ぜる開いた問いの本数</summary>
    private const int QuestionsN = 6;
    private const int DocChars = 1200;

    private static readonly JsonObject Schema = Json.Obj("""
        {
          "type": "object",
          "properties": {
            "results": {
              "type": "array",
              "description": "文章ごとの判定。文章の記号(A, B, …)と、型ごとに当てはまるか(型の並びと同じ順)",
              "items": {
                "type": "object",
                "properties": {
                  "doc": { "type": "string" },
                  "applies": { "type": "array", "items": { "type": "boolean" } }
                },
                "required": ["doc", "applies"],
                "additionalProperties": false
              }
            }
          },
          "required": ["results"],
          "additionalProperties": false
        }
        """);

    private const string SystemPrompt = """
        あなたは文章を読んで、ある見方(型)がその文章に当てはまるかを判定する係です。
        文章を書いた人や目的は知らなくてよく、推し量らないでください。
        「当てはまる」は、その型で文章の中身を無理なく説明できるときだけ。こじつければ何にでも当てはまる、は当てはまらないに数えてください。
        答えは指定された JSON の形だけで返してください。
        """;

    private static List<T> Sample<T>(IReadOnlyList<T> xs, int n, Func<double> rng)
    {
        var a = xs.ToList();
        for (var i = a.Count - 1; i > 0; i--)
        {
            var j = (int)Math.Floor(rng() * (i + 1));
            (a[i], a[j]) = (a[j], a[i]);
        }
        return a.Take(n).ToList();
    }

    private static Tally EmptyTally() => new() { Hits = 0, Total = 0, Docs = 0 };

    private static Tally AddTally(Tally a, Tally? b) =>
        b is not null ? new Tally { Hits = a.Hits + b.Hits, Total = a.Total + b.Total, Docs = a.Docs + Math.Max(0, b.Docs) } : a;

    /// <summary>1 回分の基準線を累計に足す</summary>
    public static BaselineTotals AddBaseline(BaselineTotals? totals, BaselineRun b, string at)
    {
        var t = totals ?? new BaselineTotals
        {
            Since = at,
            Count = 0,
            Mine = EmptyTally(),
            Blind = EmptyTally(),
            BlindClean = EmptyTally(),
            Questions = EmptyTally(),
        };
        return new BaselineTotals
        {
            Since = t.Since,
            Count = t.Count + 1,
            Mine = AddTally(t.Mine, b.Mine),
            Blind = AddTally(t.Blind, b.Blind),
            BlindClean = AddTally(t.BlindClean, b.BlindClean),
            Questions = AddTally(t.Questions, b.Questions),
        };
    }

    /// <summary>累計がまだ無いとき、ログに残っている基準線から足し上げる (古い順)</summary>
    public static BaselineTotals? BaselineTotalsFromLog(IReadOnlyList<LogEntry> log)
    {
        var bs = RecentBaselines(log, int.MaxValue);
        bs.Reverse();
        BaselineTotals? t = null;
        foreach (var b in bs)
            if (b.Mine.Docs >= 0) t = AddBaseline(t, b, b.At ?? "");
        return t;
    }

    /// <summary>割合の 95% の幅 (Wilson)。判定は文章ごとに独立ではないので、ざっくりした目安</summary>
    public static (double Lo, double Hi) Wilson(double hits, double total)
    {
        if (total == 0) return (0, 1);
        const double z = 1.96;
        var p = hits / total;
        var d = 1 + z * z / total;
        var c = p + z * z / (2 * total);
        var r = z * Math.Sqrt((p * (1 - p) + z * z / (4 * total)) / total);
        return (Math.Max(0, (c - r) / d), Math.Min(1, (c + r) / d));
    }

    private sealed record Doc(string Text, bool Carried, string Side, string? QuestionId)
    {
        public string Label { get; init; } = "";
    }

    /// <summary>1 日 1 回だけ測る。型か比べる文章が足りなければ何もしない (null)</summary>
    public static async Task<BaselineMeasured?> MeasureBaseline(Store store, IHead head, DateTimeOffset now, Func<double>? rng = null, CancellationToken ct = default)
    {
        rng ??= Rng.Default;
        var walk = store.Walk();
        var patterns = walk.SelfPatterns ?? [];
        var today = Time.LocalDay(now);
        if (patterns.Count == 0 || walk.LastBaselineDay == today) return null;

        var external = Sample(store.Sources(), PerSide, rng)
            .Select(src => JsLike.Slice(JsLike.Trim(store.SourceBody(src.Id) ?? ""), 0, DocChars))
            .Where(t => t.Length > 200)
            .ToList();
        var selfIds = store.Questions().Where(q => q.Track == "self").Select(q => q.Id).ToHashSet();
        // 書き損じのノートは、対照にも分母にも入れない (Ashi の改善案、2026-10-20)
        var selfNotes = store.Notes()
            .Where(n => selfIds.Contains(n.QuestionId))
            .Where(n => Guard.BlankNote(title: n.Title, findings: Guard.NoteFindings(store.NoteBody(n.Id) ?? "")) is null)
            .ToList();
        var questionText = new Dictionary<string, string>();
        foreach (var q in store.Questions()) questionText[q.Id] = q.Text;
        bool Carries(string questionId) =>
            patterns.Any(p => questionText.GetValueOrDefault(questionId, "").Contains(p, StringComparison.Ordinal));
        List<Doc> Texts(List<Note> ns) =>
            Sample(ns, PerSide, rng)
                .Select(n => new Doc(JsLike.Slice(JsLike.Trim(store.NoteBody(n.Id) ?? ""), 0, DocChars), Carries(n.QuestionId), "", n.QuestionId))
                .Where(t => t.Text.Length > 200)
                .ToList();
        var mineTexts = Texts(JsLike.SliceList(selfNotes.Where(n => n.Blind != true).ToList(), -PerSide * 3));
        var blindTexts = Texts(selfNotes.Where(n => n.Blind == true).ToList());
        if (mineTexts.Count < 2 || (blindTexts.Count < 1 && external.Count < 2)) return null;

        // 確かめの問いは外で言ったことの写しなので混ぜない
        var openQuestions = Sample(
                store.Questions().Where(q => q.Track == "self" && q.Status == "open" && q.Verify != true).ToList(), QuestionsN, rng)
            .Select(q => new Doc(q.Text, Carries(q.Id), "questions", null))
            .ToList();
        var blindQuestions = blindTexts
            .SelectMany(t => questionText.TryGetValue(t.QuestionId!, out var text)
                ? [new Doc(text, t.Carried, "blindQuestions", t.QuestionId)]
                : Array.Empty<Doc>())
            .ToList();

        // どれの文章か分からないように混ぜて、記号だけを付ける
        List<Doc> all =
        [
            .. mineTexts.Select(t => t with { Side = "mine" }),
            .. blindTexts.Select(t => t with { Side = "blind" }),
            .. external.Select(text => new Doc(text, false, "external", null)),
            .. openQuestions,
            .. blindQuestions,
        ];
        var docs = Sample(all, all.Count, rng).Select((d, i) => d with { Label = ((char)(65 + i)).ToString() }).ToList();

        var prompt = $"""
            次の型が、それぞれの文章に当てはまるかを判定してください。

            型(この順で applies に並べる):
            {string.Join("\n", patterns.Select((p, i) => $"{i + 1}. {p}"))}

            {string.Join("\n\n", docs.Select(d => $"<doc id=\"{d.Label}\">\n{d.Text}\n</doc>"))}
            """;

        var r = await head.ThinkJson(new ThinkRequest { Task = "baseline", System = SystemPrompt, Prompt = prompt, Schema = (JsonObject)Schema.DeepClone() }, ct);
        var output = r.Output;

        Tally Zero(string side) => new()
        {
            Hits = 0,
            Total = 0,
            Docs = docs.Count(d => d.Side == side),
            Carried = docs.Count(d => d.Side == side && d.Carried),
        };
        var tally = new Dictionary<string, Tally>
        {
            ["external"] = Zero("external"),
            ["blind"] = Zero("blind"),
            ["mine"] = Zero("mine"),
            ["questions"] = Zero("questions"),
            ["blindQuestions"] = Zero("blindQuestions"),
        };
        var judged = new Dictionary<string, List<JsonNode?>>();
        foreach (var res in JsLike.Arr(JsLike.Get(output, "results")))
        {
            var docLabel = JsLike.Get(res, "doc");
            var d = docs.FirstOrDefault(x => JsLike.Str(docLabel) == x.Label);
            if (d is null || JsLike.Get(res, "applies") is not JsonArray applies) continue;
            var answers = JsLike.SliceList<JsonNode?>([.. applies], 0, patterns.Count);
            judged[d.Label] = answers;
            tally[d.Side].Total += answers.Count;
            tally[d.Side].Hits += answers.Count(IsTrue);
        }
        // 元の問いの文が型に 1 つも当たらなかった対照のノートだけで数え直す
        var questionHit = docs
            .Where(d => d.Side == "blindQuestions" && judged.GetValueOrDefault(d.Label, []).Any(IsTrue))
            .Select(d => d.QuestionId)
            .ToHashSet();
        var blindClean = new Tally { Hits = 0, Total = 0, Docs = 0 };
        foreach (var d in docs)
        {
            if (d.Side != "blind" || questionHit.Contains(d.QuestionId)) continue;
            blindClean.Docs++;
            if (!judged.TryGetValue(d.Label, out var answers)) continue;
            blindClean.Total += answers.Count;
            blindClean.Hits += answers.Count(IsTrue);
        }
        var baseline = new BaselineRun
        {
            Patterns = patterns,
            External = tally["external"],
            Blind = tally["blind"],
            Mine = tally["mine"],
            Questions = tally["questions"],
            BlindQuestions = tally["blindQuestions"],
            BlindClean = blindClean,
        };
        var w2 = store.Walk();
        w2.LastBaselineDay = today;
        w2.BaselineTotals = AddBaseline(w2.BaselineTotals ?? BaselineTotalsFromLog(store.RecentLog(100_000)), baseline, Time.Iso(now));
        store.SaveWalk(w2);
        store.Log("baseline", LogData(baseline));
        return new BaselineMeasured(baseline, r.Usage);
    }

    private static bool IsTrue(JsonNode? x) => x is JsonValue v && v.GetValueKind() == global::System.Text.Json.JsonValueKind.True;

    private static JsonNode? TallyNode(Tally t) => Json.Node(t, StateJson.Default.Tally);

    /// <summary>log.jsonl の baseline の項目 ({ patterns, external, blind, mine, questions, blindQuestions, blindClean })</summary>
    private static JsonObject LogData(BaselineRun b)
    {
        var o = new JsonObject
        {
            ["patterns"] = new JsonArray([.. b.Patterns.Select(p => (JsonNode)p)]),
            ["external"] = TallyNode(b.External),
            ["blind"] = TallyNode(b.Blind),
            ["mine"] = TallyNode(b.Mine),
        };
        if (b.Questions is not null) o["questions"] = TallyNode(b.Questions);
        if (b.BlindQuestions is not null) o["blindQuestions"] = TallyNode(b.BlindQuestions);
        if (b.BlindClean is not null) o["blindClean"] = TallyNode(b.BlindClean);
        return o;
    }

    /// <summary>log.jsonl (新しい順) から、直近に測った基準線を n 回分 (新しい順)</summary>
    public static List<BaselineRun> RecentBaselines(IReadOnlyList<LogEntry> log, int n = 2)
    {
        // 本数 (docs) は 2026-09-27 から記録している。それより前の記録は docs を -1 にして「まだ無い」と取り違えない
        static Tally T(JsonNode? v)
        {
            var carried = JsLike.Get(v, "carried");
            return new Tally
            {
                Hits = JsLike.Num(JsLike.Get(v, "hits")) ?? 0,
                Total = JsLike.Num(JsLike.Get(v, "total")) ?? 0,
                Docs = JsLike.Num(JsLike.Get(v, "docs")) ?? -1,
                Carried = carried is not null ? JsLike.Num(carried) : null,
            };
        }
        return log
            .Where(x => x.Event == "baseline")
            .Take(n)
            .Select(e => new BaselineRun
            {
                At = JsLike.String(e["at"]),
                Patterns = JsLike.Arr(e["patterns"]).Select(p => JsLike.Str(p) ?? JsLike.String(p)).ToList(),
                External = T(e["external"]),
                Blind = T(e["blind"]),
                Mine = T(e["mine"]),
                Questions = JsLike.Truthy(e["questions"]) ? T(e["questions"]) : null,
                BlindQuestions = JsLike.Truthy(e["blindQuestions"]) ? T(e["blindQuestions"]) : null,
                BlindClean = JsLike.Truthy(e["blindClean"]) ? T(e["blindClean"]) : null,
            })
            .ToList();
    }

    public static BaselineRun? LatestBaseline(IReadOnlyList<LogEntry> log) => RecentBaselines(log, 1).FirstOrDefault();
}
