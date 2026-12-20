using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.Helpers;

namespace Ashi.Tests;

/// <summary>tests/guard.test.ts のうち guard 組の関数を直接呼ぶもの</summary>
[TestClass]
public sealed class GuardTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-09-24T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    private static Config SleepCfg() => new() { Sleep = new() { MinMinutes = 10, MaxMinutes = 60 } };

    [TestMethod(DisplayName = "clampSleep: 範囲に丸める")]
    public void ClampSleepRange()
    {
        Assert.AreEqual(10, Guard.ClampSleep(1, SleepCfg()));
        Assert.AreEqual(60, Guard.ClampSleep(999, SleepCfg()));
        Assert.AreEqual(30, Guard.ClampSleep(30.4, SleepCfg()));
    }

    [TestMethod(DisplayName = "clampSleep: 数でなければ下限")]
    public void ClampSleepNotNumber()
    {
        Assert.AreEqual(10, Guard.ClampSleep("ずっと", SleepCfg()));
        Assert.AreEqual(10, Guard.ClampSleep(double.NaN, SleepCfg()));
    }

    [TestMethod(DisplayName = "normalizeTheme: 表記ゆれを畳む")]
    public void NormalizeTheme()
    {
        Assert.AreEqual("rust 言語", Guard.NormalizeTheme(" Ｒｕｓｔ  言語 "));
        Assert.AreEqual("その他", Guard.NormalizeTheme(""));
        Assert.AreEqual("その他", Guard.NormalizeTheme(42));
    }

    [TestMethod(DisplayName = "acceptNewQuestions: 重複と空を落とし、上限で切り、見立てを 0〜1 に丸める")]
    public void AcceptNewQuestions()
    {
        var raw = JsonNode.Parse("""
            [
              { "text": "既にある問い" },
              { "text": "" },
              { "text": "新しい問い", "interest": 5, "importance": -1, "track": "owner" },
              { "text": "新しい 問い" },
              { "text": "二つ目" },
              { "text": "三つ目" }
            ]
            """);
        var got = Guard.AcceptNewQuestions(raw, [Q(q => q with { Text = "既にある問い" })], new Config { MaxNewQuestions = 2 }, "p1", Now);
        Assert.AreSequenceEqual(new[] { "新しい問い", "二つ目" }, got.Select(x => x.Text).ToArray());
        Assert.AreEqual(1, got[0].Interest);
        Assert.AreEqual(0, got[0].Importance);
        Assert.AreEqual(0.5, got[0].Feasibility);
        Assert.AreEqual("owner", got[0].Track);
        Assert.AreEqual("p1", got[0].ParentId);
        Assert.AreEqual("self", got[1].Track);
    }

    [TestMethod(DisplayName = "acceptNewQuestions: 形の違うものは受け取らない")]
    public void AcceptNewQuestionsBadShape()
    {
        Assert.IsEmpty(Guard.AcceptNewQuestions(JsonNode.Parse("""[null, { "text": 1 }]"""), [], new Config { MaxNewQuestions = 5 }, null, Now));
        Assert.IsEmpty(Guard.AcceptNewQuestions((JsonNode?)null, [], new Config { MaxNewQuestions = 5 }, null, Now));
    }

    [TestMethod(DisplayName = "trimOpenQuestions: 点の低いものから手放す")]
    public void TrimOpenQuestions()
    {
        var hi = Q(q => q with { Interest = 1 });
        var lo = Q(q => q with { Interest = 0 });
        var done = Q(q => q with { Status = "answered" });
        var got = Guard.TrimOpenQuestions([lo, hi, done], new Config { MaxOpenQuestions = 1 });
        Assert.AreEqual("dropped", got.Single(x => x.Id == lo.Id).Status);
        Assert.AreEqual("open", got.Single(x => x.Id == hi.Id).Status);
        Assert.AreEqual("answered", got.Single(x => x.Id == done.Id).Status);
    }

    [TestMethod(DisplayName = "acceptSelf: 短すぎ・長すぎ・文字でないものは受け取らない")]
    public void AcceptSelf()
    {
        Assert.IsNull(Guard.AcceptSelf("短い"));
        Assert.IsNull(Guard.AcceptSelf(new string('あ', 5000)));
        Assert.IsNull(Guard.AcceptSelf(new JsonObject()));
        Assert.AreEqual("私は星の名前の由来を追いかけるのが好きな歩き手だ。\n", Guard.AcceptSelf("  私は星の名前の由来を追いかけるのが好きな歩き手だ。  "));
    }

    [TestMethod(DisplayName = "allowance: 1 歩の上限と 1 日の残りの小さいほう")]
    public void Allowance()
    {
        var cfg = new Config { Budget = new() { DailyUsd = 1, StepUsd = 0.3 } };
        Assert.AreEqual(0.3, Guard.Allowance(new Budget { Day = "d", SpentUsd = 0 }, cfg));
        Assert.AreEqual(0.1, Guard.Allowance(new Budget { Day = "d", SpentUsd = 0.9 }, cfg), 0.005);
        Assert.AreEqual(0, Guard.Allowance(new Budget { Day = "d", SpentUsd = 2 }, cfg));
    }

    [TestMethod(DisplayName = "acceptProposals: 3 件まで、同じ題は数を足し、見送った案がまた出たら開き直す")]
    public void AcceptProposals()
    {
        var now = DateTimeOffset.Parse("2026-09-25T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var first = Guard.AcceptProposals(JsonNode.Parse("""
            [
              { "title": "同じテーマを回りすぎる", "why": "k8s が続いた", "idea": "連続の上限を下げる" },
              { "title": "", "why": "x", "idea": "y" },
              { "title": 1 }
            ]
            """), [], now);
        Assert.AreSequenceEqual(new[] { "同じテーマを回りすぎる" }, first.Added);
        var again = Guard.AcceptProposals(JsonNode.Parse("""[{ "title": "同じ テーマを回りすぎる", "why": "また", "idea": "" }]"""), first.Proposals, now);
        Assert.IsEmpty(again.Added);
        Assert.AreEqual(2, again.Proposals[0].Count);
        Assert.AreEqual("また", again.Proposals[0].Why);
        Assert.AreEqual("連続の上限を下げる", again.Proposals[0].Idea);

        var dismissed = again.Proposals.Select(p => p with { Status = "dismissed" }).ToList();
        var reopened = Guard.AcceptProposals(JsonNode.Parse("""[{ "title": "同じテーマを回りすぎる", "why": "", "idea": "" }]"""), dismissed, now);
        Assert.AreEqual("open", reopened.Proposals[0].Status);

        var many = Guard.AcceptProposals(
            new JsonArray([.. Enumerable.Range(0, 5).Select(i => (JsonNode)new JsonObject { ["title"] = $"案{i}", ["why"] = "", ["idea"] = "" })]), [], now);
        Assert.HasCount(3, many.Added);
    }

    [TestMethod(DisplayName = "次の一歩に書かれた問いが上限で手放されていたら開き直す。統合で手放した問いは開かない")]
    public void MarkPromisedReopens()
    {
        List<Question> qs =
        [
            Q(q => q with { Id = "aaaaaaa1", Status = "dropped" }),
            Q(q => q with { Id = "aaaaaaa2", Status = "dropped", MergedInto = "aaaaaaa3" }),
            Q(q => q with { Id = "aaaaaaa3" }),
        ];
        var next = Guard.MarkPromised(qs, ["aaaaaaa1 の続き", "aaaaaaa2 も"]);
        Assert.AreEqual("open", next[0].Status);
        Assert.AreEqual(1, next[0].Promised);
        Assert.AreEqual("dropped", next[1].Status);
        Assert.IsTrue(Guard.Reopenable(qs[0]));
    }

    [TestMethod(DisplayName = "出典ごとに読めた深さをノートに残し、要旨だけの出典で「無い」と言い切っていたら注意書きを付ける")]
    public void ReadDepthSection()
    {
        var r = Guard.ReadDepthSection(JsonNode.Parse("""
            [
              { "source": "Kalske ら 2019", "depth": "abstract" },
              { "source": "Smith 2020", "depth": "methods" },
              { "source": "", "depth": "full" },
              { "source": "x", "depth": "skimmed" }
            ]
            """), "組の作り方は論文に書かれていない。");
        Assert.AreEqual(1, r.Shallow);
        Assert.Contains("- 要旨だけ: Kalske ら 2019", r.Text);
        Assert.Contains("- 方法の節まで: Smith 2020", r.Text);
        Assert.Contains("足の注意", r.Text);
        Assert.DoesNotContain("足の注意", Guard.ReadDepthSection(JsonNode.Parse("""[{ "source": "a", "depth": "full" }]"""), "書かれていない").Text);
        Assert.AreEqual("", Guard.ReadDepthSection(null, "").Text);
    }

    [TestMethod(DisplayName = "次の一歩に書いたのに選ばれなかった問いに、点数の内訳と 1 位の点数を添える")]
    public void MissedPromisesBreakdown()
    {
        List<Question> qs =
        [
            Q(q => q with { Id = "aaaaaaa1", Interest = 0.9, Importance = 0.9, Feasibility = 0.9 }),
            Q(q => q with { Id = "aaaaaaa2", Interest = 0.5, Importance = 0.4, Feasibility = 0.6, Visits = 2, Promised = 1 }),
        ];
        var m = Guard.MissedPromises(["aaaaaaa2"], qs, []).First();
        Assert.Contains("2 位 / 2 本", m.Why);
        Assert.Contains("歩いた 2 回 −0.24", m.Why);
        Assert.Contains("面白さ 0.5・大事さ 0.4・歩けそうか 0.6", m.Why);
        Assert.Contains("1 位は 1.05", m.Why);
        Assert.Contains("続けて書かれた回数 1", m.Why);
        Assert.Contains("まだ歩いていない +0.15", Guard.ScoreBreakdown(Q(q => q with { Visits = 0 })));
    }

    [TestMethod(DisplayName = "同じ話し相手の分野から出た確かめの問いを束ね、頭の結果のうち束ねた分だけを受け取る")]
    public void VerifySiblingsAndBatch()
    {
        Question V(string id, string via, string at, Func<Question, Question>? more = null)
        {
            var q = Q(q => q with { Id = id, Verify = true, Source = "stranger", Via = via, CreatedAt = at });
            return more is null ? q : more(q);
        }
        var main = V("aaaaaaa1", "m:気象", "2026-10-01T00:00:00Z");
        List<Question> qs =
        [
            main,
            V("aaaaaaa3", "m:気象", "2026-10-03T00:00:00Z"),
            V("aaaaaaa2", "m:気象", "2026-10-02T00:00:00Z"),
            V("aaaaaaa4", "m:気象", "2026-10-04T00:00:00Z"),
            V("aaaaaaa5", "m:料理", "2026-10-02T00:00:00Z"),
            V("aaaaaaa6", "m:気象", "2026-10-02T00:00:00Z", q => q with { Status = "answered" }),
            V("aaaaaaa7", "m:気象", "2026-10-02T00:00:00Z", q => q with { Origin = new QuestionOrigin { ConversationId = "c", ReplyId = "r", Username = "u", Claim = "c" } }),
        ];
        var sib = Select.VerifySiblings(main, qs, 3);
        Assert.AreSequenceEqual(new[] { "aaaaaaa2", "aaaaaaa3" }, sib.Select(x => x.Id).ToArray());
        Assert.IsEmpty(Select.VerifySiblings(Q(q => q with { Id = "x" }), qs, 3));
        var r = Select.BatchResults(JsonNode.Parse("""
            [
              { "id": "aaaaaaa2", "result": "holds" },
              { "id": "aaaaaaa3", "result": "unreadable" },
              { "id": "aaaaaaa5", "result": "wrong" },
              { "id": "aaaaaaa2", "result": "maybe" }
            ]
            """), sib);
        Assert.AreSequenceEqual(new[] { "aaaaaaa2=holds", "aaaaaaa3=unreadable" }, r.Select(kv => $"{kv.Key}={kv.Value}").ToArray());
    }

    private static Note N(string id, string theme, string at, string? title = null) =>
        new() { Id = id, Title = title ?? $"題 {id}", Theme = theme, QuestionId = "x", Summary = "", CreatedAt = at };

    private static string Refs(IEnumerable<NoteRef> xs) => string.Join(" | ", xs.Select(x => $"{x.Id}:{x.Title}"));

    [TestMethod(DisplayName = "持ち主に言ったことのうち、拠ったノートと同じテーマで後から書いたノートがあるものを並べる")]
    public void AdviceFollowups()
    {
        List<Note> notes =
        [
            N("aaaaaaa1", "睡眠", "2026-10-01T00:00:00Z"),
            N("aaaaaaa2", "睡眠", "2026-10-05T00:00:00Z"),
            N("aaaaaaa3", "料理", "2026-10-05T00:00:00Z"),
        ];
        List<ChatEntry> chats =
        [
            new() { At = "2026-10-03T00:00:00Z", Question = "寝る前のスマホは?", Reply = "やめたほうがいい", Notes = ["aaaaaaa1"] },
            new() { At = "2026-10-04T00:00:00Z", Question = "q", Reply = "r" },
        ];
        var a = Guard.AdviceFollowups(chats, notes);
        Assert.HasCount(1, a);
        Assert.AreEqual("2026-10-03T00:00:00Z", a[0].At);
        Assert.AreEqual("寝る前のスマホは?", a[0].Question);
        Assert.AreEqual("やめたほうがいい", a[0].Reply);
        Assert.AreEqual("aaaaaaa2:題 aaaaaaa2", Refs(a[0].Later));
        Assert.IsNull(a[0].Recent);
        // 前回の内省の後の返事は、拠ったノートが無くても並べ、そのあとのノートを添える (9820c811)
        var b = Guard.AdviceFollowups(chats, notes, 2, "2026-10-03T12:00:00Z");
        Assert.HasCount(2, b);
        Assert.AreEqual("2026-10-04T00:00:00Z", b[0].At);
        Assert.AreEqual("q", b[0].Question);
        Assert.AreEqual("r", b[0].Reply);
        Assert.AreEqual("aaaaaaa2:題 aaaaaaa2 | aaaaaaa3:題 aaaaaaa3", Refs(b[0].Later));
        Assert.IsTrue(b[0].Recent);
        Assert.AreEqual("2026-10-03T00:00:00Z", b[1].At);
        Assert.AreEqual("aaaaaaa2:題 aaaaaaa2", Refs(b[1].Later));
        Assert.IsNull(b[1].Recent);
    }

    [TestMethod(DisplayName = "まだ渡していない訂正に、置いた日より後に書いた、同じ番号や ID を含むノートを添える(f2277d78)")]
    public void CorrectionFollowups()
    {
        List<Note> notes =
        [
            N("c0000001", "t", "2026-11-10T00:00:00Z", "#45799 の前の様子"),
            N("c3317268", "t", "2026-11-20T00:00:00Z", "#45799 は 11-17 に閉じられた"),
            N("c0000003", "t", "2026-11-21T00:00:00Z", "関係のない話"),
            N("c0000004", "t", "2026-11-22T00:00:00Z", "本文だけに番号がある"),
        ];
        var bodies = new Dictionary<string, string> { ["c0000004"] = "#45799 を見直した" };
        List<OwnerCorrection> pending =
        [
            new() { Id = "5b37cd99", Text = "#45799 は 11-16 時点でも止まったまま", At = "2026-11-19T00:00:00Z" },
            new() { Id = "aaaaaaaa", Text = "番号の無い訂正", At = "2026-11-01T00:00:00Z" },
        ];
        var got = Guard.CorrectionFollowups(pending, notes, id => bodies.GetValueOrDefault(id));
        Assert.AreSequenceEqual(new[] { "5b37cd99" }, got.Keys.ToArray());
        Assert.AreEqual("c3317268:#45799 は 11-17 に閉じられた | c0000004:本文だけに番号がある", Refs(got["5b37cd99"]));
        Assert.AreSequenceEqual(
            new[] { "#12", "deadbeef", "q1234567" }.Order(StringComparer.Ordinal).ToArray(),
            Guard.CorrectionKeys("5b37cd99 と #12 と deadbeef", "5b37cd99", "q1234567").Order(StringComparer.Ordinal).ToArray());
    }

    [TestMethod(DisplayName = "自己記述が ID で引いているノートに、後のノートが触れていれば行と並べる(4ab10051)")]
    public void SelfCitedFollowups()
    {
        List<Note> notes =
        [
            N("a55e1e6d", "t", "2026-11-01T00:00:00Z", "どの段が残るか"),
            N("51c134e1", "t", "2026-11-10T00:00:00Z", "a55e1e6d は要旨の読み違い"),
            N("b0000001", "t", "2026-11-02T00:00:00Z", "引かれているが後の言及なし"),
        ];
        var self = "- どの段が残るかは例によって逆だった(a55e1e6d)\n- 別の行(b0000001)\n- 知らない ID(ffffffff)";
        var got = Guard.SelfCitedFollowups(self, notes, _ => null);
        Assert.HasCount(1, got);
        Assert.AreEqual("a55e1e6d", got[0].Id);
        Assert.AreEqual("どの段が残るか", got[0].Title);
        Assert.AreEqual("- どの段が残るかは例によって逆だった(a55e1e6d)", got[0].Line);
        Assert.AreEqual("51c134e1:a55e1e6d は要旨の読み違い", Refs(got[0].Later));
    }

    [TestMethod(DisplayName = "確かめの借りと、同じ固有名を含むほかの開いた問いを組の候補にする(5affddd8)")]
    public void NamePairs()
    {
        var debt1 = Q(q => q with { Id = "6c4ce254", Text = "Scholze はパーフェクトイド空間で受賞したと言った", Verify = true });
        var debt2 = Q(q => q with { Id = "228b5688", Text = "Scholze のフィールズ賞は2018年だと言った", Verify = true });
        var old = Q(q => q with { Id = "51b7e365", Text = "Scholze の仕事は数論幾何で何を変えたか" });
        var other = Q(q => q with { Id = "99999999", Text = "The Journal の話" });
        var closed = Q(q => q with { Id = "88888888", Text = "Scholze の話", Status = "answered" });
        var pairs = Guard.NamePairs([debt1, debt2, old, other, closed]);
        Assert.AreSequenceEqual(
            new[] { "6c4ce254 51b7e365 Scholze", "228b5688 6c4ce254 Scholze", "228b5688 51b7e365 Scholze" },
            pairs.Select(p => $"{p.A.Id} {p.B.Id} {p.Name}").ToArray());
        Assert.AreSequenceEqual(new[] { "Lucherk", "正解の圧縮" }, Guard.ProperNames("The Journal と Lucherk ら 2017 と『正解の圧縮』").ToArray());
    }

    [TestMethod(DisplayName = "型の当たり率を累計し、95% の幅を出す。ログから足し上げるときは本数を記録する前の測り方を除く")]
    public void BaselineTotals()
    {
        BaselineRun B(int mine, int blind) => new()
        {
            Patterns = ["型"],
            External = new Tally { Hits = 0, Total = 4, Docs = 4 },
            Mine = new Tally { Hits = mine, Total = 4, Docs = 4 },
            Blind = new Tally { Hits = blind, Total = 4, Docs = 4 },
            BlindClean = new Tally { Hits = 0, Total = 2, Docs = 2 },
        };
        var t = Baseline.AddBaseline(null, B(1, 2), "2026-10-01T00:00:00Z");
        t = Baseline.AddBaseline(t, B(3, 0), "2026-10-02T00:00:00Z");
        Assert.AreEqual("2026-10-01T00:00:00Z", t.Since);
        Assert.AreEqual(2, t.Count);
        Assert.AreEqual("4/8/8", $"{t.Mine.Hits}/{t.Mine.Total}/{t.Mine.Docs}");
        Assert.AreEqual("2/8/8", $"{t.Blind.Hits}/{t.Blind.Total}/{t.Blind.Docs}");
        Assert.AreEqual("0/4/4", $"{t.BlindClean.Hits}/{t.BlindClean.Total}/{t.BlindClean.Docs}");
        var (lo, hi) = Baseline.Wilson(4, 8);
        Assert.IsGreaterThan(0.2, lo);
        Assert.IsLessThan(0.8, hi);
        Assert.AreEqual((0.0, 1.0), Baseline.Wilson(0, 0));
        static JsonObject T(int h, int tot, int d) => new() { ["hits"] = h, ["total"] = tot, ["docs"] = d };
        LogEntry E(string at, int mine, int blind) => new(new JsonObject
        {
            ["event"] = "baseline",
            ["at"] = at,
            ["patterns"] = new JsonArray("型"),
            ["external"] = T(0, 4, 4),
            ["mine"] = T(mine, 4, 4),
            ["blind"] = T(blind, 4, 4),
            ["blindClean"] = T(0, 2, 2),
        });
        List<LogEntry> log =
        [
            E("2026-10-02T00:00:00Z", 3, 0),
            E("2026-10-01T00:00:00Z", 1, 2),
            new(new JsonObject
            {
                ["event"] = "baseline",
                ["at"] = "2026-09-26T00:00:00Z",
                ["patterns"] = new JsonArray(),
                ["mine"] = new JsonObject { ["hits"] = 9, ["total"] = 9 },
            }),
        ];
        var fromLog = Baseline.BaselineTotalsFromLog(log);
        Assert.IsNotNull(fromLog);
        Assert.AreEqual(2, fromLog.Count);
        Assert.AreEqual("2026-10-01T00:00:00Z", fromLog.Since);
        Assert.AreEqual(4, fromLog.Mine.Hits);
        Assert.AreEqual(8, fromLog.Mine.Total);
    }

    // ---- JS と同じ書き方の部品 (TS のテストには無い。移すときの差を見張る)

    [TestMethod(DisplayName = "toFixed と Number の書き方は JS と同じ")]
    public void JsNumbers()
    {
        Assert.AreEqual("0.13", JsLike.Fixed(0.125, 2));
        Assert.AreEqual("-0.13", JsLike.Fixed(-0.125, 2));
        Assert.AreEqual("1.00", JsLike.Fixed(1.005, 2));
        Assert.AreEqual("0.00", JsLike.Fixed(-0.0, 2));
        Assert.AreEqual("1.05", JsLike.Fixed(1.05, 2));
        Assert.AreEqual("0.5", JsLike.Number(0.5));
        Assert.AreEqual("1", JsLike.Number(1));
        Assert.AreEqual("0.000001", JsLike.Number(0.000001));
        Assert.AreEqual("1e-7", JsLike.Number(1e-7));
        Assert.AreEqual("1e+21", JsLike.Number(1e21));
        Assert.AreEqual("123456789012345680000", JsLike.Number(123456789012345678901.0));
    }

    [TestMethod(DisplayName = "単語の境目は JS と同じ (日本語の字は単語の字ではない)")]
    public void JsWordBoundary()
    {
        Assert.AreSequenceEqual(new[] { "a55e1e6d" }, Guard.QuestionIds("ノートa55e1e6dは").ToArray());
        Assert.IsEmpty(Guard.QuestionIds("xa55e1e6d"));
    }
}
