using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Heads;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>
/// step (と巡回) を通す部分: tests/shelf.test.ts・feeds.test.ts・news.test.ts・blockers.test.ts・
/// claude-code.test.ts (1 日の歩数の上限)
/// </summary>
[TestClass]
public sealed class StepPartsWalkTests
{
    public TestContext TestContext { get; set; } = null!;

    private static JsonNode J(string json) => JsonNode.Parse(json)!;
    private static JsonObject O(string json) => (JsonObject)J(json);
    private static string? NoEnv(string _) => null;

    private static FakeHead Head(params (string Task, Func<ThinkRequest, JsonNode> Reply)[] rs) =>
        new(rs.ToDictionary(r => r.Task, r => r.Reply));

    private static Task<StepOutcome> Step(Store store, IHead head, DateTimeOffset now, Func<double>? rng = null,
        GetDeps? net = null, Func<string, string?>? env = null, Func<string, Task>? notify = null) =>
        Walking.Step(new WalkLegs { Store = store, Head = head, Tools = [], Now = () => now, Rng = rng, Net = net, Env = env, Notify = notify });

    /// <summary>いつも投げる頭 (TS の bad / limited)</summary>
    private sealed class ThrowingHead(Func<Exception> make) : IHead
    {
        public string Name => "bad";
        public Task<ThinkResult<JsonNode>> ThinkJson(ThinkRequest req, CancellationToken ct = default) => throw make();
    }

    private static (List<string> Sent, Func<string, Task> Notify) Collector()
    {
        var sent = new List<string>();
        return (sent, t => { sent.Add(t); return Task.CompletedTask; });
    }

    // ---- shelf.test.ts ----

    private const string Effect =
        "フランスやオーストラリアの「つながらない権利」は、施行後に働き方や連絡の習慣を実際に変えたのか?";
    private const string Define =
        "フランスやオーストラリアの「つながらない権利」は、勤務時間外の連絡を法的にどう扱い、どう定義しているのか。";

    [TestMethod(DisplayName = "内省の棚卸し: 全部の問いをテーマごとに見せ、統合の候補と持ち主からの割合を渡し、頭の統合を当てる")]
    public async Task ShelfReflect()
    {
        var now = XTest.Date("2026-09-25T12:00:00");
        var store = Helpers.FreshStore();
        store.SaveQuestions([
            Helpers.Q(x => x with { Id = "e1", Track = "self", Theme = "労働時間", Text = Effect }),
            Helpers.Q(x => x with { Id = "e2", Track = "self", Theme = "労働と時間", Text = Define }),
            .. Enumerable.Range(0, 35).Select(i => Helpers.Q(x => x with { Id = $"z{i}", Track = "self", Theme = "その他", Text = $"問い {i} 番" })),
        ]);
        store.SaveWalk(store.Walk() with { Steps = 4, RecentThemes = ["労働時間の定義", "労働時間", "労働時間の定義"] });
        var head = Head(
            ("explore", _ => Helpers.Explore()),
            ("reflect", req =>
            {
                // 30 本で切らずに全部見せる
                Assert.Contains("問い 34 番", req.Prompt);
                Assert.Contains("### その他(", req.Prompt);
                Assert.Contains("文字の近い問いの組", req.Prompt);
                Assert.Contains("持ち主から生まれたもの", req.Prompt);
                return J("""
                    {"diary":"d","self":"私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。",
                     "next_steps":[],"bridge_ideas":[],"proposals":[],"posts":[],
                     "merges":[{"keep":"e1","drop":["e2"],"theme":"つながらない権利"}],
                     "themes":[{"from":["労働時間の定義"],"to":"労働時間"}]}
                    """);
            }
        ));
        await Step(store, head, now, () => 0.99);
        var e2 = store.Questions().First(x => x.Id == "e2");
        Assert.AreEqual("dropped", e2.Status);
        Assert.AreEqual("e1", e2.MergedInto);
        Assert.AreEqual(1, store.RecentLog(3).First(e => e.Event == "reflected")["merged"]!.GetValue<int>());
        // 付け替えたテーマは歩いた記録にも当たる(割れたままだと休ませる判定が効かない)
        var themes = store.Walk().RecentThemes;
        Assert.DoesNotContain("労働時間の定義", themes);
        Assert.AreSequenceEqual(new[] { "労働時間", "労働時間", "労働時間" }, themes.TakeLast(3).ToList());
    }

    // ---- feeds.test.ts ----

    private const string Rss = """
        <?xml version="1.0"?><rss><channel>
        <item><title>k3s を Talos に移す</title><link>https://doany.io/posts/talos/</link><guid>https://doany.io/posts/talos/</guid>
        <description><![CDATA[<p>USB を焼いた &amp; ドリルを 6 回</p>]]></description><pubDate>Sat, 12 Sep 2026 00:00:00 GMT</pubDate></item>
        <item><title>Forgejo に移した</title><link>https://doany.io/posts/forgejo/</link><description>Actions の課金が止まった</description></item>
        </channel></rss>
        """;

    private static Store WithFeeds()
    {
        var store = Helpers.FreshStore("a");
        store.WriteText("ashi.json", """
            {"x":{"enabled":true},"feeds":[
              {"id":"blog","kind":"rss","target":"https://doany.io/rss.xml"},
              {"id":"gh","kind":"github","target":"5ym"},
              {"id":"x","kind":"x","target":"someone"}]}
            """);
        return store;
    }

    [TestMethod(DisplayName = "step と crawl: 頭が頼んだ足跡を次の歩みの前に読み、材料が増えたので地図を書き直す")]
    public async Task StepAndCrawl()
    {
        var store = WithFeeds();
        var now = XTest.Date("2026-09-24T12:00:00");
        var (h, deps) = Net.Exact(("https://doany.io/rss.xml", () => Res.Text(Rss, "text/xml")));
        var head = Head(
            ("explore", req =>
            {
                Assert.Contains("blog [rss]", req.Prompt);
                return Helpers.Explore(O("""{"crawl":["blog",42]}"""));
            }
        ),
            ("profile", _ => J("""{"owner":"# 地図\n\nTalos への移行を考えている人。","new_questions":[]}""")));
        await Step(store, head, now, () => 0.99, deps, NoEnv);
        Assert.AreSequenceEqual(new[] { "blog" }, store.Walk().CrawlRequests);
        Assert.IsEmpty(h.Hits);

        store.SaveWalk(store.Walk() with { SleepingUntil = null });
        await Step(store, head, now, () => 0.99, deps, NoEnv);
        Assert.AreSequenceEqual(new[] { "https://doany.io/rss.xml" }, h.Hits);
        Assert.AreSequenceEqual(new[] { "explore", "profile", "explore" }, head.Calls.Select(c => c.Task).ToList());
        Assert.Contains("Talos", store.Owner());
    }

    // ---- news.test.ts ----

    private static readonly DateTimeOffset NewsNow = XTest.Date("2026-09-26T12:00:00+09:00");

    [TestMethod(DisplayName = "持ち主への訂正の台帳: 内省で気づいた訂正を溜め、話すときに先に出させ、伝えたら渡した印を付ける")]
    public async Task OwnerCorrections()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var walker = Head(
            ("explore", _ => Helpers.Explore()),
            ("reflect", _ => J("""
                {"diary":"d","self":"私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。",
                 "next_steps":[],"bridge_ideas":[],"proposals":[],"posts":[],"merges":[],"themes":[],
                 "owner_corrections":["自分の話が報酬になる研究は追試で再現しなかった、と前に言い損ねた"]}
                """)));
        await Step(store, walker, NewsNow, () => 0.99);
        var c = (store.Walk().OwnerCorrections ?? [])[0];
        Assert.Contains("追試で再現しなかった", c.Text);
        var head = Head(("chat", _ => new JsonObject
        {
            ["reply"] = "先に訂正です",
            ["stances"] = new JsonArray(),
            ["unverified"] = new JsonArray(),
            ["delivered_corrections"] = new JsonArray(c.Id),
            ["new_questions"] = new JsonArray(),
            ["crawl"] = new JsonArray(),
        }));
        await Chat.Talk(new ChatContext { Store = store, Head = head, Tools = [], Now = () => NewsNow }, "持ち主", [], "こんにちは");
        Assert.Contains("この訂正に関係するとき、または持ち主が訂正を聞きたいと言ったときに伝えてください", head.Calls[0].Prompt);
        Assert.Contains(c.Id, head.Calls[0].Prompt);
        // 消さずに、渡した時刻の印を付ける(次の内省で一度見せてから落とす)
        var after = store.Walk().OwnerCorrections ?? [];
        Assert.AreSequenceEqual(new[] { c.Id }, after.Select(x => x.Id).ToList());
        Assert.AreEqual(Time.Iso(NewsNow), after[0].DeliveredAt);
    }

    [TestMethod(DisplayName = "止める: 持ち主が止めている間は、頭を呼ばずに休む")]
    public async Task Paused()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with { Paused = new Paused { At = Time.Iso(NewsNow), By = "持ち主" } });
        var head = Head();
        var o = await Step(store, head, NewsNow);
        Assert.AreEqual("paused", o.Kind);
        Assert.IsEmpty(head.Calls);
    }

    // ---- blockers.test.ts ----

    private static readonly DateTimeOffset BlockNow = XTest.Date("2026-09-24T12:00:00");

    [TestMethod(DisplayName = "step と弾かれたこと: 頭の鍵が通らなければ知らせ、答えられたら片づける")]
    public async Task HeadAuthBlocker()
    {
        var store = Helpers.FreshStore("a");
        var (sent, notify) = Collector();
        var bad = new ThrowingHead(() => new HeadAccessException(
            "鍵",
            new Usage { InputTokens = 0, OutputTokens = 0, CostUsd = 0 },
            new Blockage { Key = "head:auth", Title = "Claude API の鍵が通らない", Remedy = "ANTHROPIC_API_KEY" }));
        Assert.AreEqual("failed", (await Step(store, bad, BlockNow, notify: notify)).Kind);
        Assert.Contains("Claude API の鍵が通らない", sent[0]);
        Assert.AreSequenceEqual(new[] { "head:auth" }, Blockers.OpenBlockers(store).Select(b => b.Key).ToList());

        store.SaveWalk(store.Walk() with { SleepingUntil = null });
        var good = Head(("explore", _ => Helpers.Explore()));
        await Step(store, good, BlockNow, () => 0.99, notify: notify);
        Assert.IsEmpty(Blockers.OpenBlockers(store));
    }

    [TestMethod(DisplayName = "step と弾かれたこと: 頭が歩いていて弾かれたと知らせてきたら、画面に出す(通知はしない)")]
    public async Task ReportedBlock()
    {
        var store = Helpers.FreshStore("a");
        var (sent, notify) = Collector();
        var head = Head(("explore", _ => Helpers.Explore(O("""
            {"blocked":[{"target":"IEEE Xplore","reason":"論文の本文が有料","needed":"機関の購読か、著者の公開版の URL を教える"}]}
            """))));
        await Step(store, head, BlockNow, () => 0.99, notify: notify);
        var b = Blockers.OpenBlockers(store)[0];
        Assert.AreEqual("report:ieee xplore", b.Key);
        Assert.AreEqual("report", b.Source);
        // 画面には出すが、通知はしない(有料の論文や判例誌のたびに鳴っていた)
        Assert.IsEmpty(sent);
        Assert.Contains("著者の公開版", b.Remedy);
    }

    [TestMethod(DisplayName = "step と弾かれたこと: reportedBlocks は形の違うものを落とし、3 件まで")]
    public void ReportedBlocksShape()
    {
        Assert.IsEmpty(Walking.ReportedBlocks(JsonValue.Create("x")));
        Assert.IsEmpty(Walking.ReportedBlocks(J("""[{"target":"","needed":"a"},{"target":1}]""")));
        var five = new JsonArray([.. Enumerable.Range(0, 5).Select(i => (JsonNode?)new JsonObject { ["target"] = $"t{i}", ["reason"] = "", ["needed"] = "n" })]);
        Assert.HasCount(3, Walking.ReportedBlocks(five));
    }

    [TestMethod(DisplayName = "巡回と弾かれたこと: X の鍵が無ければ直し方つきで知らせる")]
    public async Task CrawlXBlocker()
    {
        var store = Helpers.FreshStore();
        store.WriteText("ashi.json", """{"x":{"enabled":true},"feeds":[{"id":"x","kind":"x","target":"me"}]}""");
        var (sent, notify) = Collector();
        await Feeds.CrawlRequested(store, ["x"], BlockNow, new GetDeps(), NoEnv, notify, TestContext.CancellationToken);
        Assert.AreEqual("X を読む鍵が無い", Blockers.OpenBlockers(store)[0].Title);
        Assert.Contains("developer.x.com", sent[0]);
    }

    // ---- claude-code.test.ts (1 日の歩数の上限) ----

    private static readonly DateTimeOffset StepsNow = XTest.Date("2026-09-25T12:00:00");

    [TestMethod(DisplayName = "1 日の歩数の上限: 上限まで歩いたら翌日まで休み、頭を呼ばない")]
    public async Task StepsLimit()
    {
        var store = Helpers.FreshStore("a");
        store.SaveBudget(new Budget { Day = Time.LocalDay(StepsNow), SpentUsd = 0, InputTokens = 0, OutputTokens = 0, Steps = 30 });
        var head = Head(("explore", _ => Helpers.Explore()));
        var o = await Step(store, head, StepsNow);
        Assert.AreEqual("broke", o.Kind);
        Assert.AreEqual("steps", o.Reason);
        Assert.IsEmpty(head.Calls);
    }

    [TestMethod(DisplayName = "1 日の歩数の上限: 頭を呼んだら 1 歩数える")]
    public async Task CountsStep()
    {
        var store = Helpers.FreshStore("a");
        await Step(store, Head(("explore", _ => Helpers.Explore())), StepsNow, () => 0.99);
        Assert.AreEqual(1, store.Budget(Time.LocalDay(StepsNow)).Steps);
    }

    [TestMethod(DisplayName = "1 日の歩数の上限: サブスクの上限に当たったら長く休む")]
    public async Task SubscriptionLimit()
    {
        var store = Helpers.FreshStore("a");
        var limited = new ThrowingHead(() => new HeadAccessException(
            "上限",
            new Usage { InputTokens = 0, OutputTokens = 0, CostUsd = 0 },
            ClaudeCodeHead.SubscriptionBlockage(429, "usage limit") ?? new Blockage { Key = "", Title = "", Remedy = "" }));
        var o = await Step(store, limited, StepsNow, notify: _ => Task.CompletedTask);
        Assert.AreEqual("failed", o.Kind);
        Assert.AreEqual(360 * 60_000, Time.Ms(Time.Parse(store.Walk().SleepingUntil)!.Value) - Time.Ms(StepsNow));
    }
}
