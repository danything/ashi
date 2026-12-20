using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/stranger.test.ts のうち、guard・select・baseline の関数を直接呼ぶ部分</summary>
[TestClass]
public sealed partial class StrangerGuardTests
{
    public TestContext TestContext { get; set; } = null!;

    // TS は new Date("2026-09-25T12:00:00") (ローカル時刻)。ここで使う関数は日の差と 1 日 1 回の判定しか見ない
    private static readonly DateTimeOffset Now = new(2026, 9, 25, 12, 0, 0, TimeSpan.Zero);

    private static Question Q(Func<Question, Question>? over = null) => Helpers.Q(over);

    private static Config Cfg()
    {
        var c = ConfigRules.Default();
        c.ThemeStreakLimit = 3;
        c.ThemeWindow = 10;
        c.ThemeWindowMax = 3;
        c.DetourRate = 0;
        c.OwnerShare = 0;
        return c;
    }

    private static string Pick(Selection c) => c is Choice ch ? $"{ch.Question.Id}:{ch.Reason}" : "seed";

    private static string Show(Tally t) => $"{t.Hits}/{t.Total}/{t.Docs}/{t.Carried?.ToString() ?? "-"}";

    [GeneratedRegex("<doc id=\"(\\w)\">\n([^\n]*)")]
    private static partial Regex Doc();

    private static JsonNode Results(ThinkRequest req, Func<string, bool> applies)
    {
        var arr = new JsonArray();
        foreach (Match m in Doc().Matches(req.Prompt))
            arr.Add(new JsonObject { ["doc"] = m.Groups[1].Value, ["applies"] = new JsonArray { applies(m.Groups[2].Value) } });
        return new JsonObject { ["results"] = arr };
    }

    [TestMethod(DisplayName = "よそ者から来た問いが持ち主由来のテーマに入ったら、着地として数える")]
    public void LandingHome()
    {
        List<Question> qs =
        [
            Q(q => q with { Id = "o", Track = "owner", Theme = "稼働表" }),
            Q(q => q with { Track = "self", Theme = "稼働表", Source = "stranger" }),
            Q(q => q with { Track = "self", Theme = "アリの巣", Source = "stranger" }),
        ];
        Assert.AreEqual((1, 0, 2, 0), Guard.StrangerLanding(qs, []));
    }

    [TestMethod(DisplayName = "よそ者の問いが、前からあった自分のテーマに入ったら own と数える")]
    public void LandingOwn()
    {
        List<Question> qs =
        [
            Q(q => q with { Track = "self", Theme = "設計と外れ値", CreatedAt = "2026-09-25T01:00:00Z" }),
            Q(q => q with { Track = "self", Theme = "設計と外れ値", Source = "stranger", CreatedAt = "2026-09-25T05:00:00Z" }),
            Q(q => q with { Track = "self", Theme = "鉄道の勾配", Source = "stranger", CreatedAt = "2026-09-25T05:00:00Z" }),
        ];
        Assert.AreEqual((0, 1, 2, 0), Guard.StrangerLanding(qs, []));
    }

    [TestMethod(DisplayName = "確かめる問いは、2 日歩かれなければ点数に関係なく先に歩く")]
    public void VerifyAfterTwoDays()
    {
        var hi = Q(q => q with { Id = "hi", Interest = 1, Importance = 1, CreatedAt = "2026-09-20T00:00:00Z" });
        var check = Q(q => q with { Id = "chk", Interest = 0, Importance = 0, Verify = true, CreatedAt = "2026-09-24T00:00:00Z" });
        string P(string at) => Pick(Select.SelectQuestion([hi, check], [], Cfg(), () => 0.9, DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.AreEqual("hi:score", P("2026-09-25T00:00:00Z"));
        Assert.AreEqual("chk:verify", P("2026-09-26T01:00:00Z"));
    }

    [TestMethod(DisplayName = "確かめの先回しは直近 10 歩で 3 歩まで。X の約束を先に")]
    public void VerifyWindow()
    {
        var hi = Q(q => q with { Id = "hi", Interest = 1, Importance = 1 });
        var memo = Q(q => q with { Id = "memo", Theme = "確かめること", Verify = true, CreatedAt = "2026-09-20T00:00:00Z" });
        var x = Q(q => q with
        {
            Id = "x",
            Theme = "確かめること",
            CreatedAt = "2026-09-22T00:00:00Z",
            Origin = new QuestionOrigin { ConversationId = "c", ReplyId = "r", Username = "u", Claim = "c" },
        });
        string P(string[] recent) => Pick(Select.SelectQuestion([hi, memo, x], recent, Cfg(), () => 0.9, new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero)));
        const string v = "確かめること";
        Assert.AreEqual("x:verify", P(["a", v, "b", v]));
        // 3 歩に達したら先に回さず、テーマも休ませる
        Assert.AreEqual("hi:score", P([v, "a", v, "b", v]));
    }

    [TestMethod(DisplayName = "足どりを、次の一歩に書いた問い ID と照らす")]
    public void WalkTrail()
    {
        List<LogEntry> log =
        [
            new(new JsonObject { ["event"] = "walked", ["questionId"] = "aaaaaaa2", ["question"] = "b", ["theme"] = "t", ["found"] = "none" }),
            new(new JsonObject { ["event"] = "walked", ["questionId"] = "aaaaaaa1", ["question"] = "a", ["theme"] = "t" }),
            new(new JsonObject { ["event"] = "reflected" }),
            new(new JsonObject { ["event"] = "walked", ["questionId"] = "old00000", ["question"] = "old", ["theme"] = "t" }),
        ];
        var t = Guard.WalkTrail(log, ["[aaaaaaa1] を歩く", "91be18ca を確かめる", "ID の無い一歩"]);
        Assert.AreSequenceEqual(
            new[] { "aaaaaaa1:note:true", "aaaaaaa2:none:false" },
            t.Steps.Select(s => $"{s.QuestionId}:{s.Result}:{(s.Promised ? "true" : "false")}").ToArray());
        Assert.AreSequenceEqual(new[] { "aaaaaaa1", "91be18ca" }, t.Promised.ToArray());
        Assert.AreSequenceEqual(new[] { "aaaaaaa1" }, t.Kept.ToArray());
        Assert.AreEqual(1, t.Unmatched);
    }

    [TestMethod(DisplayName = "よそ者との会話で、自分の型の言葉を最初の返事で持ち込んだか、相手が先に言ったかを数える")]
    public void PatternHits()
    {
        List<DialogueTurn> turns =
        [
            new() { By = "stranger", Text = "素数の分布は独立に見えて、実は…" },
            new() { By = "ashi", Text = "独立に見えるかは、誰が測るかで変わりそう" },
            new() { By = "stranger", Text = "共有された段の話?" },
        ];
        Assert.AreSequenceEqual(
            new[] { "独立:True:True", "誰が測る:True:False" },
            Guard.PatternHits(turns, ["独立", "誰が測る", "共有"]).Select(h => $"{h.Word}:{h.FirstReply}:{h.StrangerFirst}").ToArray());
    }

    [TestMethod(DisplayName = "自己記述を書き直すたびに版を積み、最初の版とぼかしの数を内省に見せる (hedgeStats の部分だけ)")]
    public void HedgeStats()
    {
        var first = Guard.HedgeStats("記録は誰が読むかで意味が変わるのかもしれない。たぶんそうだと思う。");
        var second = Guard.HedgeStats("記録は必ず誰が読むかで意味が変わる。明らかにそうだ。");
        Assert.IsGreaterThan(second.Hedges, first.Hedges);
        Assert.IsGreaterThan(0, second.Asserts);
    }

    [TestMethod(DisplayName = "次の一歩に 2 回続けて書かれた問いは先に歩き、上限で手放さない。歩かれなかった理由も出す")]
    public void PromisedTwice()
    {
        List<Question> qs =
        [
            Q(q => q with { Id = "4d18fd51", Track = "self", Interest = 0, Importance = 0, Theme = "型" }),
            Q(q => q with { Id = "aaaaaaa1", Track = "self", Interest = 1, Importance = 1 }),
        ];
        qs = Guard.MarkPromised(qs, ["[4d18fd51] を歩く"]);
        Assert.AreEqual(1, qs[0].Promised);
        string P() => Pick(Select.SelectQuestion(qs, [], Cfg(), () => 0.9, Now));
        Assert.AreEqual("aaaaaaa1:score", P());
        qs = Guard.MarkPromised(qs, ["4d18fd51 を今度こそ"]);
        Assert.AreEqual("4d18fd51:promised", P());
        // 上限 1 本でも、約束した問いは手放さない
        var cap = ConfigRules.Default();
        cap.MaxOpenQuestions = 1;
        var trimmed = Guard.TrimOpenQuestions(qs, cap);
        Assert.AreEqual("open", trimmed.First(x => x.Id == "4d18fd51").Status);
        // 書かれなくなったら印は消える
        Assert.IsNull(Guard.MarkPromised(qs, [])[0].Promised);
        var why = Guard.MissedPromises(["4d18fd51", "42ca7820"], [.. qs, Q(q => q with { Id = "42ca7820", Status = "dropped" })], ["型"]);
        Assert.Contains("テーマ「型」を休ませていた", why[0].Why);
        Assert.Contains("上限で", why[1].Why);
    }

    private static string Long(string s) => string.Concat(Enumerable.Repeat(s, 40));

    [TestMethod(DisplayName = "型の当たり率の基準線を、外の文章と自分のノートを混ぜて 1 日 1 回測る")]
    public async Task BaselineDaily()
    {
        var store = Helpers.FreshStore();
        for (var i = 0; i < 3; i++)
            store.AddSource(new Source { Id = $"5ec0000{i}", Title = "t", Kind = "paste", CreatedAt = "" }, Long($"外の文章{i}。"));
        for (var i = 0; i < 3; i++)
        {
            var n = i;
            store.SaveQuestions([.. store.Questions(), Q(q => q with { Id = $"self000{n}", Track = "self" })]);
            store.AddNote(new Note { Id = $"abcdef1{i}", Title = "n", Theme = "t", QuestionId = $"self000{i}", Summary = "", CreatedAt = "" }, Long($"自分のノート{i}。"));
        }
        store.SaveWalk(store.Walk() with { SelfPatterns = ["当たり前は誰かの選択だった"] });
        // 自分のノートにだけ当てはまると答える
        var head = new FakeHead(new() { ["baseline"] = req => Results(req, t => t.StartsWith("自分", StringComparison.Ordinal)) });
        var r = await Baseline.MeasureBaseline(store, head, Now, () => 0.3, TestContext.CancellationToken);
        Assert.IsNotNull(r);
        Assert.AreEqual("0/3/3/0", Show(r.Baseline.External));
        Assert.AreEqual("3/3/3/0", Show(r.Baseline.Mine));
        Assert.AreEqual("0/0/0/0", Show(r.Baseline.Blind));
        Assert.DoesNotContain("<self>", head.Calls[0].System);
        Assert.IsNull(await Baseline.MeasureBaseline(store, head, Now, ct: TestContext.CancellationToken));
        var latest = Baseline.LatestBaseline(store.RecentLog(5));
        Assert.IsNotNull(latest);
        Assert.AreEqual(3, latest.Mine.Hits);
    }

    [TestMethod(DisplayName = "基準線に問いの文も混ぜ、元の問いが型に当たらなかった対照だけでも数える")]
    public async Task BaselineQuestions()
    {
        var store = Helpers.FreshStore();
        void Add(string id, string text, string body, bool blind)
        {
            store.SaveQuestions([.. store.Questions(), Q(q => q with { Id = id, Track = "self", Text = text, Status = "answered" })]);
            store.AddNote(new Note { Id = $"{id}aaaaaa", Title = "n", Theme = "t", QuestionId = id, Summary = "", CreatedAt = "", Blind = blind }, Long(body));
        }
        Add("a1", "ふつうの問い", "自分のノート、選択。", false);
        Add("a2", "ふつうの問い", "自分のノート、選択。", false);
        Add("b1", "誰がいつ選択したか", "対照のノート、選択。", true);
        Add("b2", "ふつうの問い", "対照のノート。", true);
        store.SaveQuestions(
        [
            .. store.Questions(),
            Q(q => q with { Id = "o1", Track = "self", Text = "いつ選択になったか" }),
            Q(q => q with { Id = "o2", Track = "self", Text = "ふつうの開いた問い" }),
            Q(q => q with { Id = "v1", Track = "self", Text = "選択の確かめ", Verify = true }),
        ]);
        store.SaveWalk(store.Walk() with { SelfPatterns = ["誰かの選択"] });
        var head = new FakeHead(new() { ["baseline"] = req => Results(req, t => t.Contains("選択", StringComparison.Ordinal)) });
        var r = await Baseline.MeasureBaseline(store, head, Now, () => 0.3, TestContext.CancellationToken);
        Assert.IsNotNull(r);
        // 確かめの問いは混ぜない
        Assert.IsNotNull(r.Baseline.Questions);
        Assert.AreEqual((1d, 2d, 2d), (r.Baseline.Questions.Hits, r.Baseline.Questions.Total, r.Baseline.Questions.Docs));
        Assert.IsNotNull(r.Baseline.BlindQuestions);
        Assert.AreEqual((1d, 2d, 2d), (r.Baseline.BlindQuestions.Hits, r.Baseline.BlindQuestions.Total, r.Baseline.BlindQuestions.Docs));
        Assert.AreEqual((1d, 2d), (r.Baseline.Blind.Hits, r.Baseline.Blind.Total));
        // 問いが型に当たった b1 を除くと、対照は当たらない
        Assert.IsNotNull(r.Baseline.BlindClean);
        Assert.AreEqual("0/1/1/-", Show(r.Baseline.BlindClean));
        var latest = Baseline.LatestBaseline(store.RecentLog(5));
        Assert.IsNotNull(latest?.BlindClean);
        Assert.AreEqual(1, latest.BlindClean.Docs);
    }

    [TestMethod(DisplayName = "基準線の対照に、自己記述を渡さずに書いたノートを使う(外の文章が無くても測れる)")]
    public async Task BaselineBlindNotes()
    {
        var store = Helpers.FreshStore();
        (string Id, bool Blind, string Body)[] notes =
        [
            ("abcdef10", false, "自分のノート0。"),
            ("abcdef11", false, "自分のノート1。"),
            ("abcdef12", true, "対照のノート。"),
        ];
        foreach (var (id, blind, body) in notes)
        {
            var qid = $"5e1f{id[4..]}";
            store.SaveQuestions([.. store.Questions(), Q(q => q with { Id = qid, Track = "self" })]);
            store.AddNote(new Note { Id = id, Title = "n", Theme = "t", QuestionId = qid, Summary = "", CreatedAt = "", Blind = blind ? true : null }, Long(body));
        }
        store.SaveWalk(store.Walk() with { SelfPatterns = ["誰が測る"] });
        var head = new FakeHead(new() { ["baseline"] = req => Results(req, t => t.StartsWith("自分", StringComparison.Ordinal)) });
        var r = await Baseline.MeasureBaseline(store, head, Now, () => 0.3, TestContext.CancellationToken);
        Assert.IsNotNull(r);
        Assert.AreEqual("2/2/2/0", Show(r.Baseline.Mine));
        Assert.AreEqual("0/1/1/0", Show(r.Baseline.Blind));
        Assert.AreEqual(0, r.Baseline.External.Docs);
    }

    [TestMethod(DisplayName = "自分で「記憶だけで」「うろ覚え」などの印を付けた文は、申告に無くても全部拾う")]
    public void MarkedClaims()
    {
        string[] said =
        [
            "藍は葉を潰すだけでは染まらず、還元の手間が要る、とうろ覚えで言います。大青とインディゴは色素が同じ、と記憶だけで言いますね。",
            "接着は試験の仕方で順位が入れ替わる、というのは記憶の印象です。ここは関係ない文。",
        ];
        var marked = Guard.MarkedClaims(said);
        Assert.HasCount(3, marked);
        var merged = Guard.MergeClaims(["藍は葉を潰すだけでは染まらず、還元の手間が要る"], marked);
        Assert.HasCount(3, merged);
        Assert.Contains(x => x.Contains("大青", StringComparison.Ordinal), merged);
        Assert.Contains(x => x.Contains("接着", StringComparison.Ordinal), merged);
    }

    [TestMethod(DisplayName = "次の一歩のノートの ID は問いの ID に置き換え、どちらでもない ID には印を付ける")]
    public void NormalizeIntentions()
    {
        var output = Guard.NormalizeIntentions(
            ["c43d9b58 の続きを歩く", "ffffffff を確かめる", "[aaaaaaa1] を歩く"],
            [new Note { Id = "c43d9b58", QuestionId = "aaaaaaa2" }],
            [Q(q => q with { Id = "aaaaaaa1" }), Q(q => q with { Id = "aaaaaaa2" })]);
        Assert.Contains("aaaaaaa2", output[0]);
        Assert.DoesNotContain("c43d9b58", output[0]);
        Assert.Contains("※ffffffff は問いの ID ではない", output[1]);
        Assert.AreEqual("[aaaaaaa1] を歩く", output[2]);
    }

    [TestMethod(DisplayName = "本数を記録する前の基準線も数字で出し、前回と並べる")]
    public void RecentBaselinesOld()
    {
        var bs = Baseline.RecentBaselines(
        [
            new((JsonObject)JsonNode.Parse("""
                {"event":"baseline","at":"2026-09-27T01:00:00Z","patterns":["p"],
                 "mine":{"hits":2,"total":8,"docs":4},"blind":{"hits":0,"total":2,"docs":1},"external":{"hits":0,"total":8,"docs":4}}
                """)!),
            new((JsonObject)JsonNode.Parse("""
                {"event":"baseline","at":"2026-09-26T15:05:00Z","patterns":["p"],
                 "mine":{"hits":4,"total":28},"external":{"hits":0,"total":28}}
                """)!),
        ]);
        Assert.HasCount(2, bs);
        Assert.AreEqual("4/28/-1/-", Show(bs[1].Mine));
    }
}
