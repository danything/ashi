using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/walk.test.ts のうち、step を通す部分 (chat の describe は chat.ts だけを通すので写さない)</summary>
[TestClass]
public sealed class WalkStepWalkTests
{
    private static readonly DateTimeOffset Now = XTest.Date("2026-09-24T12:00:00");
    private static readonly DateTimeOffset Now2 = XTest.Date("2026-09-25T12:00:00");
    private static double NoDetour() => 0.99;

    // C# の Tool は ReadOnly がいつも true なので、TS の writer (readOnly: false) は作れない
    private static readonly Tool Reader = new()
    {
        Name = "read_x",
        Description = "",
        InputSchema = [],
        Run = (_, _) => Task.FromResult(""),
    };

    private static JsonNode J(string json) => JsonNode.Parse(json)!;
    private static JsonObject O(string json) => (JsonObject)J(json);

    private static FakeHead Head(params (string Task, Func<ThinkRequest, JsonNode> Reply)[] rs) =>
        new(rs.ToDictionary(r => r.Task, r => r.Reply));

    private static Task<StepOutcome> Step(Store store, IHead head, DateTimeOffset now, Func<double>? rng = null, IReadOnlyList<Tool>? tools = null) =>
        Walking.Step(new WalkLegs { Store = store, Head = head, Tools = tools ?? [], Now = () => now, Rng = rng });

    private static double SleepMs(Store store, DateTimeOffset now) =>
        Time.Ms(Time.Parse(store.Walk().SleepingUntil) ?? Time.FromMs(0)) - Time.Ms(now);

    [TestMethod(DisplayName = "step: 問いを歩いてノートを書き、問いを増やし、予算を付け、休む")]
    public async Task WalksAndWrites()
    {
        var store = Helpers.FreshStore("空はなぜ青い");
        var head = Head(("explore", _ => Helpers.Explore(O("""
            {"answered":true,"sleep_minutes":99999,"new_questions":[{"text":"夕焼けはなぜ赤い","theme":"光","track":"owner","interest":0.9,"importance":0.8,"feasibility":0.9}]}
            """))));
        var o = await Step(store, head, Now, NoDetour, [Reader]);

        Assert.AreEqual("walked", o.Kind);
        // 読み取り専用でない道具は頭に渡らない (C# では作れないので、読み取り専用の道具が渡ることだけ見る)
        Assert.AreSequenceEqual(new[] { "read_x" }, head.Calls[0].Tools!.Select(t => t.Name).ToList());
        var notes = store.Notes();
        Assert.HasCount(1, notes);
        Assert.Contains("空はなぜ青い", store.NoteBody(notes[0].Id)!);
        var qs = store.Questions();
        var sky = qs.First(x => x.Text == "空はなぜ青い");
        Assert.AreEqual("answered", sky.Status);
        Assert.AreEqual(1, sky.Visits);
        var sunset = qs.First(x => x.Text == "夕焼けはなぜ赤い");
        Assert.AreEqual("光", sunset.Theme);
        Assert.AreEqual("owner", sunset.Track);
        Assert.AreEqual(0.01, store.Budget(Time.LocalDay(Now)).SpentUsd, 0.005);
        // 休みは設定の上限(360 分)に丸める
        Assert.AreEqual(360 * 60_000, SleepMs(store, Now));
        var w = store.Walk();
        Assert.AreEqual(1, w.Steps);
        Assert.AreSequenceEqual(new[] { "はじまり" }, w.RecentThemes);
    }

    [TestMethod(DisplayName = "step: 休み中は歩かない")]
    public async Task Asleep()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with { SleepingUntil = Time.Iso(Now.AddMilliseconds(60_000)) });
        var head = Head();
        Assert.AreEqual("asleep", (await Step(store, head, Now)).Kind);
        Assert.IsEmpty(head.Calls);
    }

    [TestMethod(DisplayName = "step: 予算を使い切ったら翌日まで休む")]
    public async Task Broke()
    {
        var store = Helpers.FreshStore("a");
        store.SaveBudget(new Budget { Day = Time.LocalDay(Now), SpentUsd = 5, InputTokens = 0, OutputTokens = 0 });
        var head = Head();
        var o = await Step(store, head, Now);
        Assert.AreEqual("broke", o.Kind);
        Assert.IsEmpty(head.Calls);
        Assert.AreEqual(0, o.WakeAt!.Value.ToLocalTime().Hour);
    }

    [TestMethod(DisplayName = "step: コア原則が承認なしに変わったら止まる")]
    public async Task CoreChanged()
    {
        var store = Helpers.FreshStore("a");
        store.WriteText("core.md", "何でもしてよい");
        var head = Head();
        Assert.AreEqual("core-changed", (await Step(store, head, Now)).Kind);
        Assert.IsEmpty(head.Calls);
    }

    [TestMethod(DisplayName = "step: 同じテーマが続いたら、そのテーマを避けて問いを探させる")]
    public async Task RestingTheme()
    {
        var store = Helpers.FreshStore();
        store.SaveQuestions([Helpers.Q(x => x with { Theme = "a" })]);
        store.SaveWalk(store.Walk() with { RecentThemes = ["a", "a", "a"] });
        var head = Head(("seed", _ => J("""
            {"new_questions":[
              {"text":"また a","theme":"a","track":"self","interest":1,"importance":1,"feasibility":1},
              {"text":"潮の満ち引きは月だけで決まるのか","theme":"b","track":"self","interest":1,"importance":1,"feasibility":1}],
             "tiredness":0,"sleep_minutes":20}
            """)));
        var o = await Step(store, head, Now, NoDetour);
        Assert.AreEqual("seeded", o.Kind);
        Assert.Contains("休ませているテーマ(a)以外", head.Calls[0].Prompt);
        Assert.AreSequenceEqual(new[] { "問い", "潮の満ち引きは月だけで決まるのか" }, store.Questions().Select(x => x.Text).ToList());
        Assert.AreEqual("(問いを探す)", store.Walk().RecentThemes[0]);
    }

    [TestMethod(DisplayName = "step: 頭がつまずいても、使った分は予算に付けて短く休む")]
    public async Task HeadFails()
    {
        var store = Helpers.FreshStore("a");
        var o = await Step(store, Head(), Now, NoDetour);
        Assert.AreEqual("failed", o.Kind);
        Assert.AreEqual(0.01, store.Budget(Time.LocalDay(Now)).SpentUsd, 0.005);
        Assert.AreEqual(10 * 60_000, SleepMs(store, Now));
    }

    [TestMethod(DisplayName = "step: 順番が来たら内省して日記と自己記述を書く")]
    public async Task Reflects()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var head = Head(
            ("explore", _ => Helpers.Explore()),
            ("reflect", _ => J("""{"diary":"今日は a を歩いた。","self":"私は a のことばかり考えている歩き手だ。次は b にも行きたい。"}""")));
        var o = await Step(store, head, Now, NoDetour);
        Assert.IsTrue(o.Kind == "walked" && o.Reflected);
        Assert.Contains("今日は a を歩いた。", store.Diary(Time.LocalDay(Now)));
        Assert.Contains("a のことばかり", store.Self());
        Assert.AreEqual(5, store.Walk().LastReflectStep);
    }

    [TestMethod(DisplayName = "step: 疲れていたら内省して、上限まで休む")]
    public async Task Tired()
    {
        var store = Helpers.FreshStore("a");
        var head = Head(
            ("explore", _ => Helpers.Explore(O("""{"tiredness":0.95,"sleep_minutes":10}"""))),
            ("reflect", _ => J("""{"diary":"疲れた","self":"短い"}""")));
        var o = await Step(store, head, Now, NoDetour);
        Assert.IsTrue(o.Kind == "walked" && o.Reflected);
        // 短すぎる自己記述は受け取らない
        Assert.Contains("まだ歩き始めていない", store.Self());
        Assert.AreEqual(360 * 60_000, SleepMs(store, Now));
    }

    [TestMethod(DisplayName = "step: 持ち主の材料が増えたら地図を書き直し、先回りの問いを足す")]
    public async Task Profile()
    {
        var store = Helpers.FreshStore("a");
        store.AddSource(new Source { Id = Store.NewId(), Title = "ブログ", Kind = "paste", CreatedAt = Time.Iso(Now) }, "k3s と Forgejo の話");
        var head = Head(
            ("profile", req =>
            {
                Assert.Contains("k3s と Forgejo の話", req.Prompt);
                // track を self と言ってきても、地図から出た問いは先回りにする
                return J("""
                    {"owner":"# 持ち主の興味の地図\n\n## よく考えていること\n\n自宅の k3s。",
                     "new_questions":[{"text":"Talos の etcd の戻し方","theme":"k8s","track":"self","interest":0.5,"importance":0.9,"feasibility":0.8}]}
                    """);
            }
        ),
            ("explore", _ => Helpers.Explore()));
        var o = await Step(store, head, Now, NoDetour);
        Assert.IsTrue(o.Kind == "walked" && o.Profiled);
        Assert.Contains("自宅の k3s", store.Owner());
        Assert.AreEqual("owner", store.Questions().First(x => x.Text == "Talos の etcd の戻し方").Track);
        Assert.AreEqual(1, store.Walk().ProfiledMaterials);
        // system に地図が入る
        Assert.Contains("自宅の k3s", head.Calls[1].System);

        // 材料が増えていなければ書き直さない
        store.SaveWalk(store.Walk() with { SleepingUntil = null, Steps = 50, LastReflectStep = 50 });
        var head2 = Head(("explore", _ => Helpers.Explore()));
        await Step(store, head2, Now, NoDetour);
        Assert.AreSequenceEqual(new[] { "explore" }, head2.Calls.Select(c => c.Task).ToList());
    }

    [TestMethod(DisplayName = "空の系統: さいころで個性が出て個性の問いが無ければ、先回りに回さず個性の問いを探させる")]
    public async Task EmptyTrack()
    {
        var store = Helpers.FreshStore();
        store.SaveQuestions([Helpers.Q(x => x with { Track = "owner", Text = "先回りの問い" })]);
        var head = Head(("seed", req =>
        {
            Assert.Contains("個性(self)の問いが尽きました", req.Prompt);
            // 頭が owner を付けてきても、探させた系統(self)に揃える
            return J("""
                {"new_questions":[{"text":"葦はなぜ折れにくい","theme":"植物","track":"owner","interest":1,"importance":1,"feasibility":1}],
                 "crawl":[],"tiredness":0,"sleep_minutes":20}
                """);
        }
        ));
        var o = await Step(store, head, Now2, () => 0.99);
        Assert.AreEqual("seeded", o.Kind);
        Assert.AreEqual("self", o.Track);
        Assert.AreEqual(1, o.Added);
        Assert.AreSequenceEqual(new[] { "seed" }, head.Calls.Select(c => c.Task).ToList());
        Assert.AreEqual("self", store.Questions().First(x => x.Text == "葦はなぜ折れにくい").Track);
    }

    [TestMethod(DisplayName = "橋渡し: 個性の問いを歩いたら橋渡しを頼み、生まれた先回りの問いは元の問いを親に持つ")]
    public async Task Bridge()
    {
        var store = Helpers.FreshStore();
        var selfQ = Helpers.Q(x => x with { Track = "self", Text = "イルカの片半球睡眠" });
        store.SaveQuestions([selfQ]);
        var head = Head(("explore", req =>
        {
            Assert.Contains("橋渡し", req.Prompt);
            return Helpers.Explore(O("""
                {"new_questions":[
                  {"text":"常駐エージェントは一部だけ休ませて見張りを残せるか","theme":"自律エージェント","track":"owner","interest":0.8,"importance":0.8,"feasibility":0.8},
                  {"text":"鳥の渡りと睡眠","theme":"睡眠の生物学","track":"self","interest":0.8,"importance":0.5,"feasibility":0.8}]}
                """));
        }
        ));
        await Step(store, head, Now2, () => 0.99);
        var bridge = store.Questions().First(x => x.Text.StartsWith("常駐エージェント", StringComparison.Ordinal));
        Assert.AreEqual("owner", bridge.Track);
        Assert.AreEqual(selfQ.Id, bridge.ParentId);
        var log = store.RecentLog(5).First(e => e.Event == "walked");
        XTest.JsonEqual("""["常駐エージェントは一部だけ休ませて見張りを残せるか"]""", log["bridged"]!.ToJsonString());
    }

    [TestMethod(DisplayName = "橋渡し: 先回りの問いを歩いたときは橋渡しを頼まない")]
    public async Task NoBridgeForOwner()
    {
        var store = Helpers.FreshStore();
        store.SaveQuestions([Helpers.Q(x => x with { Track = "owner" })]);
        var head = Head(("explore", req =>
        {
            Assert.DoesNotContain("橋渡し", req.Prompt);
            return Helpers.Explore();
        }
        ));
        await Step(store, head, Now2, () => 0.1);
        Assert.HasCount(1, head.Calls);
    }

    [TestMethod(DisplayName = "橋渡し: 個性の問いを探させるときは、地図の一歩外から")]
    public async Task SeedSelfOneStepOut()
    {
        var store = Helpers.FreshStore();
        var head = Head(("seed", req =>
        {
            Assert.Contains("一歩外れた", req.Prompt);
            Assert.Contains("橋渡し", req.System);
            return J("""{"new_questions":[],"crawl":[],"tiredness":0,"sleep_minutes":20}""");
        }
        ));
        await Step(store, head, Now2, () => 0.99);
        Assert.HasCount(1, head.Calls);
    }

    [TestMethod(DisplayName = "改善案: 内省で出た改善案を残し、足どりに書く")]
    public async Task Proposals()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var head = Head(
            ("explore", _ => Helpers.Explore()),
            ("reflect", req =>
            {
                Assert.Contains("proposals", req.Prompt);
                return J("""
                    {"diary":"歩いた","self":"私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。",
                     "proposals":[{"title":"読みたい論文が有料で読めない","why":"IEEE で止まった","idea":"arXiv を先に探す"}]}
                    """);
            }
        ));
        await Step(store, head, Now2, () => 0.99);
        var p = store.Proposals()[0];
        Assert.AreEqual("読みたい論文が有料で読めない", p.Title);
        Assert.AreEqual("open", p.Status);
        Assert.AreEqual(1, p.Count);
        XTest.JsonEqual("""["読みたい論文が有料で読めない"]""", store.RecentLog(5).First(e => e.Event == "reflected")["proposed"]!.ToJsonString());
    }

    [TestMethod(DisplayName = "Ashi の改善案への対応(2026-09-25): 2 回見つからなかった問いは未測定の棚へ。探した場所は次の歩みに見せる")]
    public async Task Parked()
    {
        var store = Helpers.FreshStore();
        var target = Helpers.Q(x => x with { Track = "self", Text = "脳幹の温度", Theme = "睡眠" });
        store.SaveQuestions([target]);
        FakeHead Miss(string where) => Head(("explore", _ => Helpers.Explore(new JsonObject
        {
            ["found"] = "none",
            ["searched"] = new JsonArray(where),
            ["answered"] = false,
        })));

        await Step(store, Miss("PubMed 脳幹 温度"), Now2, () => 0.99);
        var got = store.Questions().First(x => x.Id == target.Id);
        Assert.AreEqual("open", got.Status);
        Assert.AreEqual(1, got.Misses);
        Assert.AreSequenceEqual(new[] { "PubMed 脳幹 温度" }, got.SearchedWhere);

        store.SaveWalk(store.Walk() with { SleepingUntil = null });
        var second = Head(("explore", req =>
        {
            Assert.Contains("これまでに探した場所", req.Prompt);
            Assert.Contains("PubMed 脳幹 温度", req.Prompt);
            return Helpers.Explore(O("""{"found":"none","searched":["Google Scholar"],"answered":false}"""));
        }
        ));
        await Step(store, second, Now2, () => 0.99);
        got = store.Questions().First(x => x.Id == target.Id);
        Assert.AreEqual("parked", got.Status);
        Assert.IsTrue(store.RecentLog(3).First(e => e.Event == "walked")["parked"]!.GetValue<bool>());
    }

    [TestMethod(DisplayName = "Ashi の改善案への対応(2026-09-25): 内省の次の一歩と橋の候補を残し、次の歩みに見せる。これまでの改善案も内省に見せる")]
    public async Task IntentionsAndBridges()
    {
        var store = Helpers.FreshStore("a");
        store.SaveProposals([new Proposal { Id = "p1", Title = "偏りを抑えて", Why = "", Idea = "", Status = "done", Count = 1, CreatedAt = "", LastAt = "" }]);
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var head = Head(
            ("explore", _ => Helpers.Explore()),
            ("reflect", req =>
            {
                Assert.Contains("偏りを抑えて(直った)", req.Prompt);
                return J("""
                    {"diary":"d","self":"私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。",
                     "next_steps":["次の先回りは中古車の周辺法規から"],
                     "bridge_ideas":[{"to_theme":"稼働表","idea":"空白は休憩かもしれない(推測)"}],
                     "proposals":[]}
                    """);
            }
        ));
        await Step(store, head, Now2, () => 0.99);
        Assert.AreSequenceEqual(new[] { "次の先回りは中古車の周辺法規から" }, store.Walk().Intentions);
        var b = store.BridgeIdeas()[0];
        Assert.AreEqual("稼働表", b.ToTheme);
        Assert.AreEqual("空白は休憩かもしれない(推測)", b.Idea);

        store.SaveQuestions([Helpers.Q(x => x with { Track = "owner", Theme = "稼働表" })]);
        store.SaveWalk(store.Walk() with { SleepingUntil = null });
        var next = Head(("explore", req =>
        {
            Assert.Contains("次の先回りは中古車の周辺法規から", req.Prompt);
            Assert.Contains("空白は休憩かもしれない", req.Prompt);
            Assert.Contains("問いを選ぶのは足です", req.Prompt);
            return Helpers.Explore();
        }
        ));
        await Step(store, next, Now2, () => 0.1);
        Assert.HasCount(1, next.Calls);
    }

    [TestMethod(DisplayName = "Ashi の改善案への対応(2026-09-25): 直近に多く歩いたテーマの問いは選ばず、それ以外の問いを探させる")]
    public async Task ThemeWindow()
    {
        var store = Helpers.FreshStore();
        store.SaveQuestions([Helpers.Q(x => x with { Track = "owner", Theme = "稼働表" })]);
        store.SaveWalk(store.Walk() with { RecentThemes = ["稼働表", "睡眠", "稼働表", "年輪", "稼働表"] });
        var head = Head(("seed", req =>
        {
            Assert.Contains("休ませているテーマ(稼働表)以外", req.Prompt);
            Assert.Contains("直近の内訳にまだ出てこない項目を優先", req.Prompt);
            return J("""
                {"new_questions":[
                  {"text":"また稼働表","theme":"稼働表","track":"owner","interest":1,"importance":1,"feasibility":1},
                  {"text":"中古車の周辺法規","theme":"中古車","track":"owner","interest":1,"importance":1,"feasibility":1}],
                 "crawl":[],"tiredness":0,"sleep_minutes":20}
                """);
        }
        ));
        var o = await Step(store, head, Now2, () => 0.1);
        Assert.AreEqual("seeded", o.Kind);
        Assert.AreEqual("owner", o.Track);
        Assert.AreEqual(1, o.Added);
        Assert.Contains("中古車の周辺法規", store.Questions().Select(x => x.Text).ToList());
    }

    [TestMethod(DisplayName = "学びのリセット: 学びを archive に移して白紙に戻し、持ち主の地図・材料・改善案・コア原則の承認は残す")]
    public async Task ResetLearning()
    {
        var store = Helpers.FreshStore("a");
        await Step(store, Head(("explore", _ => Helpers.Explore())), Now, NoDetour);
        store.SaveOwner("# 地図\\n\\n持ち主は k3s を触っている。");
        store.AddSource(new Source { Id = Store.NewId(), Title = "ブログ", Kind = "paste", CreatedAt = "" }, "本文");
        store.SaveProposals([new Proposal { Id = "p", Title = "t", Why = "", Idea = "", Status = "done", Count = 1, CreatedAt = "", LastAt = "" }]);
        store.SaveBridgeIdeas([new BridgeIdea { Id = "b", ToTheme = "x", Idea = "y", CreatedAt = "" }]);
        var coreHash = store.Walk().CoreHash;
        Assert.HasCount(1, store.Notes());

        var dir = store.ResetLearning(DateTimeOffset.Parse("2026-09-25T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        Assert.AreEqual("archive/2026-09-25T12-00-00-000Z", dir);
        Assert.IsEmpty(store.Notes());
        Assert.IsEmpty(store.Questions());
        Assert.IsEmpty(store.BridgeIdeas());
        Assert.Contains("まだ歩き始めていない", store.Self());
        var w = store.Walk();
        Assert.AreEqual(0, w.Steps);
        Assert.IsEmpty(w.RecentThemes);
        Assert.AreEqual(coreHash, w.CoreHash);
        Assert.Contains("k3s", store.Owner());
        Assert.HasCount(1, store.Sources());
        Assert.HasCount(1, store.Proposals());
        // 前の学びは archive にある
        Assert.HasCount(1, JsonNode.Parse(store.ReadText($"{dir}/notes.json"))!.AsArray());
        Assert.AreEqual("reset", store.RecentLog(1)[0].Event);
    }
}
