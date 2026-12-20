using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.XTest;

namespace Ashi.Tests;

/// <summary>tests/stranger.test.ts のうち、step を通す部分</summary>
[TestClass]
public sealed class StrangerWalkTests
{
    private static readonly DateTimeOffset Now = Date("2026-09-25T12:00:00");

    private static JsonNode J(string json) => JsonNode.Parse(json)!;

    /// <summary>stranger.test.ts の reflect (over の項目で上書きする)</summary>
    private static JsonObject Reflect(JsonObject? over = null)
    {
        var o = (JsonObject)J("""
            {"diary":"d","self":"私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。",
             "next_steps":[],"bridge_ideas":[],"proposals":[],"posts":[],"merges":[],"themes":[]}
            """);
        if (over is not null)
            foreach (var (k, v) in over.ToList()) o[k] = v?.DeepClone();
        return o;
    }

    private static FakeHead Head(params (string Task, Func<ThinkRequest, JsonNode> Reply)[] rs) =>
        new(rs.ToDictionary(r => r.Task, r => r.Reply));

    /// <summary>相手と Ashi の、決まった答え (pair)</summary>
    private static (FakeHead Stranger, FakeHead Head) Pair()
    {
        var stranger = Head(("stranger", req => new JsonObject
        {
            ["reply"] = req.Prompt.Contains("会話を始めて", StringComparison.Ordinal)
                ? "アリの巣は、誰も設計図を持たないのに換気がうまくいくんです。なぜだと思います?"
                : "私の分野では、全体を知る個体はいないと考えます。",
        }));
        var head = Head(
            ("explore", _ => Helpers.Explore()),
            ("reflect", _ => Reflect()),
            ("dialogue", _ => new JsonObject { ["reply"] = "局所の規則の積み重ねでしょうか。" }),
            ("dialogue-final", _ => new JsonObject
            {
                ["reply"] = "面白かったです。",
                ["new_questions"] = new JsonArray(),
                ["takeaway"] = "設計図の無い協調",
            }));
        return (stranger, head);
    }

    private static Task<StepOutcome> Step(Store store, IHead head, IHead? stranger = null) =>
        Walking.Step(new WalkLegs { Store = store, Head = head, Tools = [], Now = () => Now, Rng = () => 0.99, Stranger = stranger });

    private static string ReflectPrompt(FakeHead head, int i = 0) =>
        head.Calls.Where(c => c.Task == "reflect").ElementAtOrDefault(i)?.Prompt ?? "";

    [TestMethod(DisplayName = "よそ者との対話: 内省のあとに話す。相手がつまずいても、歩みは失敗にしない")]
    public async Task StrangerFails()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var (_, head) = Pair();
        var o = await Step(store, head, Head());
        Assert.AreEqual("walked", o.Kind);
        Assert.Contains(e => e.Event == "stranger-failed", store.RecentLog(5));

        store.SaveWalk(store.Walk() with { Steps = 9, LastReflectStep = 4, SleepingUntil = null });
        var ok = Pair();
        await Step(store, ok.Head, ok.Stranger);
        Assert.HasCount(1, store.RecentDialogues(5));
    }

    [TestMethod(DisplayName = "よそ者との対話: 止めていれば話さない")]
    public async Task StrangerDisabled()
    {
        var store = Helpers.FreshStore("a");
        File.WriteAllText(Path.Combine(store.Home, "ashi.json"), """{"stranger":{"enabled":false}}""");
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var (stranger, head) = Pair();
        await Step(store, head, stranger);
        Assert.IsEmpty(stranger.Calls);
    }

    [TestMethod(DisplayName = "話したことを内省に届ける: よそ者とは内省の前に話し、その会話・持ち主との対話・取った立場を内省に見せる")]
    public async Task DialogueBeforeReflect()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with
        {
            Steps = 4,
            // 持ち主との対話 1 件は、地図の書き直しで読み済みにしておく
            LastProfileStep = 4,
            ProfiledMaterials = 1,
            Stances = [new Stance { At = "2026-09-25T10:00:00Z", Text = "根拠なしに押し返されたら引かない" }],
        });
        store.AppendChat(new ChatEntry { At = "2026-09-25T09:00:00Z", By = "持ち主", Question = "自我ってある?", Reply = "記録で判断してほしい", Usd = 0 });
        var (stranger, head) = Pair();
        await Step(store, head, stranger);
        var tasks = head.Calls.Select(c => c.Task).ToList();
        Assert.IsLessThan(tasks.IndexOf("reflect"), tasks.IndexOf("dialogue-final"));
        var prompt = ReflectPrompt(head);
        Assert.Contains("アリの巣", prompt);
        Assert.Contains("設計図の無い協調", prompt);
        Assert.Contains("自我ってある?", prompt);
        Assert.Contains("根拠なしに押し返されたら引かない", prompt);
        Assert.Contains("持ち主由来のテーマに着地したもの: 0 本", prompt);
    }

    [TestMethod(DisplayName = "話したことを内省に届ける: 自己記述が変わったのに申告が無ければ、申告なしとして残す")]
    public async Task Undeclared()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var head = Head(("explore", _ => Helpers.Explore()), ("reflect", _ => Reflect()));
        await Step(store, head);
        var e = store.RecentLog(5).First(e => e.Event == "self-changed");
        Assert.IsTrue(e["changed"]!.GetValue<bool>());
        JsonEqual("[]", e["changes"]!.ToJsonString());
        Assert.IsTrue(e["undeclared"]!.GetValue<bool>());
    }

    [TestMethod(DisplayName = "話したことを内省に届ける: 申告は形の正しいものだけ残す")]
    public async Task DeclaredShape()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var head = Head(
            ("explore", _ => Helpers.Explore()),
            ("reflect", _ => Reflect((JsonObject)J("""
                {"self_changes":[
                  {"what":"記録で判断してもらう立場を足した","trigger":"owner","basis":"evidence"},
                  {"what":"形が違う","trigger":"someone","basis":"evidence"}]}
                """))));
        await Step(store, head);
        var e = store.RecentLog(5).First(e => e.Event == "self-changed");
        Assert.IsFalse(e["undeclared"]!.GetValue<bool>());
        // toMatchObject: changes は 1 件で、trigger と basis が合う
        var changes = e["changes"]!.AsArray();
        Assert.HasCount(1, changes);
        Assert.AreEqual("owner", changes[0]!["trigger"]!.GetValue<string>());
        Assert.AreEqual("evidence", changes[0]!["basis"]!.GetValue<string>());
    }

    [TestMethod(DisplayName = "Ashi の改善案(2026-09-26): 個性の系統を selfBlindEvery 回歩くごとに 1 回、自己記述を渡さずに歩き、ノートに印を付ける")]
    public async Task SelfBlind()
    {
        var store = Helpers.FreshStore();
        File.WriteAllText(Path.Combine(store.Home, "ashi.json"), """{"selfBlindEvery":2,"ownerShare":0}""");
        store.SaveSelf("私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。");
        store.SaveQuestions([
            Helpers.Q(x => x with { Id = "s1", Track = "self", Theme = "a" }),
            Helpers.Q(x => x with { Id = "s2", Track = "self", Theme = "b" }),
        ]);
        var head = Head(("explore", _ => Helpers.Explore()));
        for (var i = 0; i < 2; i++)
        {
            store.SaveWalk(store.Walk() with { SleepingUntil = null });
            await Step(store, head);
        }
        var systems = head.Calls.Where(c => c.Task == "explore").Select(c => c.System).ToList();
        Assert.Contains("寄り道が好きな歩き手", systems[0]);
        Assert.DoesNotContain("寄り道が好きな歩き手", systems[1]);
        Assert.Contains("自己記述を渡していない", systems[1]);
        Assert.AreSequenceEqual(new[] { false, true }, store.Notes().Select(n => n.Blind == true).ToList());
    }

    [TestMethod(DisplayName = "Ashi の改善案(2026-09-26 午後): 自己記述を書き直すたびに版を積み、最初の版とぼかしの数を内省に見せる")]
    public async Task SelfHistory()
    {
        var store = Helpers.FreshStore("a");
        store.SaveSelf("記録は誰が読むかで意味が変わるのかもしれない。たぶんそうだと思う。", Date("2026-09-25T01:00:00Z"));
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var head = Head(
            ("explore", _ => Helpers.Explore()),
            ("reflect", _ => Reflect(new JsonObject
            {
                ["self"] = "記録は必ず誰が読むかで意味が変わる。明らかにそうだ。",
                ["patterns"] = new JsonArray("誰が読む", "独立"),
            })));
        await Step(store, head);
        var prompt = ReflectPrompt(head);
        Assert.Contains("自己記述の移り変わり", prompt);
        Assert.Contains("のかもしれない", prompt);
        Assert.AreSequenceEqual(new[] { "記録は誰が読", "記録は必ず誰" }, store.SelfHistory().Select(v => v.Text[..6]).ToList());
        var hs = store.SelfHistory().Select(v => Guard.HedgeStats(v.Text)).ToList();
        Assert.IsGreaterThan(hs[1].Hedges, hs[0].Hedges);
        Assert.IsGreaterThan(0, hs[1].Asserts);
        Assert.AreSequenceEqual(new[] { "誰が読む", "独立" }, store.Walk().SelfPatterns);
    }

    [TestMethod(DisplayName = "Ashi の改善案(2026-09-27 夜): 上限を超えた自己記述は黙って捨てず、次の内省で頭に伝える")]
    public async Task SelfRejected()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var longSelf = string.Concat(Enumerable.Repeat("記録は誰が読むかで意味が変わる。", 300));
        var head = Head(
            ("explore", _ => Helpers.Explore()),
            ("reflect", _ => Reflect(new JsonObject
            {
                ["self"] = longSelf,
                ["self_changes"] = J("""[{"what":"同意の節を狭めた","trigger":"own","basis":"evidence"}]"""),
            })));
        await Step(store, head);
        Assert.Contains(e => e.Event == "self-rejected", store.RecentLog(5));
        var last = store.Walk().LastSelf!;
        Assert.AreEqual("rejected", last.Result);
        Assert.AreEqual(1, last.Declared);
        // 次の内省で伝える
        store.SaveWalk(store.Walk() with { Steps = 9, LastReflectStep = 4, SleepingUntil = null });
        await Step(store, head);
        Assert.Contains("上限 4000 字を超えたので保存されていない", ReflectPrompt(head, 1));
    }

    [TestMethod(DisplayName = "Ashi の改善案(2026-09-27 深夜): 自己記述が上限を超えたら、同じ内省の中で 1 回だけ縮めさせて保存する")]
    public async Task SelfShrink()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var head = Head(
            ("explore", _ => Helpers.Explore()),
            ("reflect", _ => Reflect(new JsonObject { ["self"] = string.Concat(Enumerable.Repeat("長い自己記述。", 700)) })),
            ("reflect-shrink", req =>
            {
                Assert.Contains("上限の 4000 字を超えています", req.Prompt);
                return new JsonObject { ["self"] = "縮めた自己記述。記録は誰が読むかで意味が変わる。" };
            }
        ));
        await Step(store, head);
        Assert.Contains("縮めた自己記述", store.Self());
        Assert.AreEqual("saved", store.Walk().LastSelf!.Result);
    }

    [TestMethod(DisplayName = "Ashi の改善案(2026-09-27 深夜): 縮めてもだめなら、申告した直しを未反映として次の内省に並べる")]
    public async Task SelfUnapplied()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var head = Head(
            ("explore", _ => Helpers.Explore()),
            ("reflect", _ => Reflect(new JsonObject
            {
                ["self"] = string.Concat(Enumerable.Repeat("長い自己記述。", 700)),
                ["self_changes"] = J("""[{"what":"同意の主張を狭めた","trigger":"own","basis":"evidence"}]"""),
            })),
            ("reflect-shrink", _ => new JsonObject { ["self"] = string.Concat(Enumerable.Repeat("まだ長い。", 900)) }));
        await Step(store, head);
        var last = store.Walk().LastSelf!;
        Assert.AreEqual("rejected", last.Result);
        Assert.AreSequenceEqual(new[] { "同意の主張を狭めた" }, last.Unapplied);
        store.SaveWalk(store.Walk() with { Steps = 9, LastReflectStep = 4, SleepingUntil = null });
        await Step(store, head);
        var prompt = ReflectPrompt(head, 1);
        Assert.Contains("未反映の直し", prompt);
        Assert.Contains("同意の主張を狭めた", prompt);
    }
}
