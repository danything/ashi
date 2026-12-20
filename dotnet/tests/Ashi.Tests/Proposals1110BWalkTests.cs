using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.WalkTestsCKit;

namespace Ashi.Tests;

/// <summary>tests/proposals-1110-b.test.ts のうち、step・walk.ts を通す部分 (guard の部分は Proposals1110BGuardTests)</summary>
[TestClass]
public sealed class Proposals1110BWalkTests
{
    private static readonly DateTimeOffset Now = Date("2026-11-10T12:00:00");

    /// <summary>歩く問いを 1 歩だけ歩かせる (前の歩みの眠りは解く)</summary>
    private static async Task<(StepOutcome Outcome, FakeHead Head)> WalkOnce(Store store, JsonObject answer)
    {
        store.SaveWalk(store.Walk() with { SleepingUntil = null });
        var head = new FakeHead(new() { ["explore"] = _ => Helpers.Explore(answer) });
        var outcome = await Step(store, head, Now, 0.1);
        return (outcome, head);
    }

    private static LogEntry? WalkedLog(Store store) => LogOf(store, "walked");

    /// <summary>内省の頭の答え (何も変えない)</summary>
    private static JsonObject ReflectReply() => Json.Obj("""
        { "diary": "d", "self": "私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。", "next_steps": [], "bridge_ideas": [], "proposals": [], "posts": [], "merges": [], "themes": [] }
        """);

    /// <summary>1 歩歩かせて内省まで進め、内省に渡した文を返す</summary>
    private static async Task<string> ReflectPromptOf(Store store)
    {
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var head = new FakeHead(new()
        {
            ["explore"] = _ => Helpers.Explore(),
            ["reflect"] = _ => ReflectReply(),
        });
        await Step(store, head, Now, 0.99);
        return head.Calls.FirstOrDefault(c => c.Task == "reflect")?.Prompt ?? "";
    }

    private static Question? ById(Store store, string id) => store.Questions().FirstOrDefault(x => x.Id == id);

    // ---- P1 ----

    [TestMethod(DisplayName = "P1: よそ者の問いの着地に、確かめの借りを数えない: 内省の文に、着地の数に入れていない借りの本数を書く")]
    public async Task ReflectShowsVerifyDebt()
    {
        var store = Helpers.FreshStore("a");
        store.SaveQuestions([
            .. store.Questions(),
            Helpers.Q(x => x with { Track = "self", Theme = "アリの巣", Source = "stranger" }),
            Helpers.Q(x => x with { Track = "self", Theme = "確かめること", Source = "stranger", Verify = true, Status = "answered" }),
        ]);
        var p = await ReflectPromptOf(store);
        Assert.Contains("よそ者から来た個性の問い 1 本のうち", p);
        Assert.Contains("確かめの借り 1 本は着地の数に入れていない", p);
    }

    [TestMethod(DisplayName = "P1: よそ者の問いの着地に、確かめの借りを数えない: 借りが無ければ、内省の文に借りの注記を出さない")]
    public async Task ReflectNoDebtNote()
    {
        var store = Helpers.FreshStore("a");
        store.SaveQuestions([.. store.Questions(), Helpers.Q(x => x with { Track = "self", Theme = "アリの巣", Source = "stranger" })]);
        Assert.DoesNotContain("着地の数に入れていない", await ReflectPromptOf(store));
    }

    // ---- P4 ----

    [TestMethod(DisplayName = "P4: 確かめきれなかった歩みで点数を下げない: 見つからない歩みを重ねても点数は下がらず、missesToPark 回で棚に移って歩かれなくなる")]
    public async Task MissesDoNotLowerScore()
    {
        var store = Helpers.FreshStore();
        var target = Helpers.Q(x => x with { Track = "owner" });
        store.SaveQuestions([target]);
        var before = Select.Score(target);
        await WalkOnce(store, new JsonObject { ["found"] = "none" });
        var once = ById(store, target.Id);
        Match("""{ "status": "open", "visits": 1, "misses": 1 }""", once);
        Assert.AreEqual(before, Select.Score(once!), 0.005);
        await WalkOnce(store, new JsonObject { ["found"] = "none" });
        var twice = ById(store, target.Id);
        Assert.AreEqual(2, store.Config().MissesToPark);
        Match("""{ "status": "parked", "visits": 2, "misses": 2 }""", twice);
        // 棚に移った問いは、点数が高いままでも選ばれない
        var next = Select.SelectQuestion(store.Questions(), store.Walk().RecentThemes, store.Config(), () => 0.1, Now);
        Assert.IsNotInstanceOfType<Choice>(next);
    }

    [TestMethod(DisplayName = "P4: 確かめきれなかった歩みで点数を下げない: 束ねた相手が読めなかったら、歩いた回数と一緒に見つからなかった回数が付き、点数は下がらない")]
    public async Task UnreadableMate()
    {
        var store = Helpers.FreshStore();
        var main = Helpers.Q(x => x with { Id = "main0001", Track = "owner", Verify = true, Source = "stranger", Via = "fake:地質", Interest = 0.9, CreatedAt = "2026-11-01T00:00:00Z" });
        var mate = Helpers.Q(x => x with { Id = "mate0001", Track = "owner", Verify = true, Source = "stranger", Via = "fake:地質", Interest = 0.2, CreatedAt = "2026-11-02T00:00:00Z" });
        store.SaveQuestions([main, mate]);
        var before = Select.Score(mate);
        await WalkOnce(store, Json.Obj("""
            { "answered": true, "found": "yes", "checked": [
              { "id": "main0001", "result": "holds", "note": "" },
              { "id": "mate0001", "result": "unreadable", "note": "" } ] }
            """));
        var walked = WalkedLog(store);
        Assert.IsNotNull(walked);
        Assert.AreEqual("main0001", walked["questionId"]!.GetValue<string>());
        var after = ById(store, "mate0001");
        Match("""{ "status": "open", "visits": 1, "misses": 1, "verifyResult": "unreadable" }""", after);
        Assert.AreEqual(before, Select.Score(after!), 0.005);
    }

    // ---- P6 ----

    private static Question Debt() => Helpers.Q(x => x with
    {
        Id = "debt0001",
        Text = "持ち主に記憶で言った、方言の敬語の分布の話は合っているか",
        Track = "owner",
        Theme = "確かめること",
        Verify = true,
        Source = "chat",
    });

    [TestMethod(DisplayName = "P6: 新しく確かめられなかった歩み(incomplete)で問いを閉じない: answered と incomplete を両方 true で返しても、問いは開いたままで、見つからなかった回数が付く")]
    public async Task IncompleteKeepsOpen()
    {
        var store = Helpers.FreshStore();
        store.SaveQuestions([Debt()]);
        var (outcome, _) = await WalkOnce(store, Json.Obj("""{ "answered": true, "incomplete": true, "found": "partial" }"""));
        Assert.AreEqual("walked", outcome.Kind);
        Match("""{ "status": "open", "visits": 1, "misses": 1, "verifyResult": "unreadable" }""", store.Questions()[0]);
        // ノートは残すが、答えのノートにしない印を付ける
        Assert.HasCount(1, store.Notes());
        Assert.IsTrue(store.Notes()[0].Incomplete);
        // 持ち主に「答えが出た」と渡さない
        Assert.IsEmpty(store.Walk().OwnerCorrections ?? []);
        Match("""{ "answered": false, "incomplete": true, "parked": false }""", WalkedLog(store)?.Raw);
    }

    [TestMethod(DisplayName = "P6: 新しく確かめられなかった歩み(incomplete)で問いを閉じない: incomplete が続けば、missesToPark 回で棚に移る")]
    public async Task IncompleteParks()
    {
        var store = Helpers.FreshStore();
        store.SaveQuestions([Debt()]);
        await WalkOnce(store, Json.Obj("""{ "answered": true, "incomplete": true }"""));
        await WalkOnce(store, Json.Obj("""{ "answered": true, "incomplete": true }"""));
        Match("""{ "status": "parked", "visits": 2, "misses": 2 }""", store.Questions()[0]);
    }

    [TestMethod(DisplayName = "P6: 新しく確かめられなかった歩み(incomplete)で問いを閉じない: incomplete が無い・真偽値でないときは今までどおり閉じ、持ち主への答えを台帳に積む")]
    public async Task NonBooleanIncompleteCloses()
    {
        foreach (var incomplete in new JsonNode?[] { null, false, "true", 1 })
        {
            var store = Helpers.FreshStore();
            store.SaveQuestions([Debt()]);
            var answer = Json.Obj("""{ "answered": true, "found": "yes" }""");
            if (incomplete is not null) answer["incomplete"] = incomplete;
            await WalkOnce(store, answer);
            Match("""{ "status": "answered", "verifyResult": "holds" }""", store.Questions()[0]);
            Assert.AreEqual(0, store.Questions()[0].Misses ?? 0);
            Assert.IsNull(store.Notes()[0].Incomplete);
            Match("""[{ "kind": "answer", "questionId": "debt0001" }]""", store.Walk().OwnerCorrections);
            Assert.IsNull(WalkedLog(store)?["incomplete"]);
        }
    }

    [TestMethod(DisplayName = "P6: 新しく確かめられなかった歩み(incomplete)で問いを閉じない: incomplete のノートでは、also_answered の近い問いを閉じない(断ったことはログに残す)")]
    public async Task IncompleteRefusesAlsoAnswered()
    {
        static Question Near() => Helpers.Q(x => x with
        {
            Id = "near0001",
            Text = "持ち主に記憶で言った、方言の敬語の分布の話は合っているのか",
            Track = "owner",
            Interest = 0.1,
            Importance = 0.1,
        });
        // 対照: incomplete でなければ閉じる
        var open = Helpers.FreshStore();
        open.SaveQuestions([Debt(), Near()]);
        var done = await WalkOnce(open, Json.Obj("""{ "answered": true, "found": "yes", "also_answered": ["near0001"] }"""));
        Assert.Contains("near0001", done.Head.Calls[0].Prompt);
        Assert.AreEqual("answered", open.Questions().First(x => x.Id == "near0001").Status);

        var store = Helpers.FreshStore();
        store.SaveQuestions([Debt(), Near()]);
        await WalkOnce(store, Json.Obj("""{ "answered": true, "incomplete": true, "also_answered": ["near0001"] }"""));
        Match("""{ "status": "open", "visits": 0 }""", ById(store, "near0001"));
        Match("""{ "alsoRefused": ["near0001"] }""", WalkedLog(store)?.Raw);
        Assert.IsNull(WalkedLog(store)?["alsoAnswered"]);
    }

    [TestMethod(DisplayName = "P6: 新しく確かめられなかった歩み(incomplete)で問いを閉じない: incomplete の歩みでは、束ねた問いも閉じず、読めなかった扱いにする")]
    public async Task IncompleteBatchUnreadable()
    {
        var store = Helpers.FreshStore();
        store.SaveQuestions([
            Helpers.Q(x => x with { Id = "main0001", Track = "owner", Verify = true, Source = "stranger", Via = "fake:地質", Interest = 0.9 }),
            Helpers.Q(x => x with { Id = "mate0001", Track = "owner", Verify = true, Source = "stranger", Via = "fake:地質", Interest = 0.2 }),
        ]);
        await WalkOnce(store, Json.Obj("""
            { "answered": true, "incomplete": true, "checked": [
              { "id": "main0001", "result": "holds", "note": "" },
              { "id": "mate0001", "result": "wrong", "note": "前のノートの言い方" } ] }
            """));
        foreach (var id in new[] { "main0001", "mate0001" })
        {
            var x = ById(store, id);
            Match("""{ "status": "open", "visits": 1, "misses": 1, "verifyResult": "unreadable" }""", x);
            Assert.IsNull(x?.VerifyNote);
        }
        JsonEqual("""{ "mate0001": "unreadable" }""", WalkedLog(store)?["batch"]);
    }

    [TestMethod(DisplayName = "P6: 新しく確かめられなかった歩み(incomplete)で問いを閉じない: 内省で incomplete のノートを根拠に閉じようとしても閉じず、ログに残す")]
    public async Task ReflectRefusesIncompleteNote()
    {
        var store = Helpers.FreshStore("a");
        var other = Helpers.Q(x => x with { Id = "other001", Track = "owner", Interest = 0.1 });
        store.SaveQuestions([.. store.Questions(), other]);
        store.AddNote(new Note
        {
            Id = "note0001",
            Title = "束ね直し",
            Theme = "t",
            QuestionId = "gone0001",
            Summary = "前のノートをまとめ直した",
            CreatedAt = "2026-11-09T00:00:00Z",
            Incomplete = true,
        }, "# 束ね直し\n\n本文");
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var head = new FakeHead(new()
        {
            ["explore"] = _ => Helpers.Explore(),
            ["reflect"] = _ => With(ReflectReply(), Json.Obj("""{ "close_by_note": [{ "question_id": "other001", "note_id": "note0001" }] }""")),
        });
        await Step(store, head, Now, 0.99);
        Assert.AreEqual("open", store.Questions().First(x => x.Id == "other001").Status);
        var log = LogOf(store, "reflected");
        JsonEqual("""[{ "id": "other001", "note": "note0001" }]""", log?["closeRefused"]);
        Assert.IsNull(log?["closedByNote"]);
    }

    // ---- P14 ----

    [TestMethod(DisplayName = "P14: 核は合い、言い足しだけ外れた確かめの結果(overstated): 歩いた確かめの問いは、checked に自分の ID があればそれを優先し、無ければ今までどおり推す")]
    public void MainVerifyResultPrefersChecked()
    {
        var v = Helpers.Q(x => x with { Id = "v", Verify = true });
        Assert.AreEqual("overstated", Walking.MainVerifyResult(v, Json.Obj("""
            { "checked": [{ "id": "v", "result": "overstated", "note": "言い過ぎ" }], "correction": "言い方を直す", "answered": true, "found": "yes" }
            """)));
        Assert.AreEqual("wrong", Walking.MainVerifyResult(v, Json.Obj("""
            { "checked": [{ "id": "other", "result": "overstated" }], "correction": "違った", "answered": true, "found": "yes" }
            """)));
        Assert.AreEqual("holds", Walking.MainVerifyResult(v, Json.Obj("""
            { "checked": [{ "id": "v", "result": "mostly" }], "correction": "", "answered": true, "found": "yes" }
            """)));
        // 新しく確かめられなかった歩みは、何を書いていても読めなかった扱い
        Assert.AreEqual("unreadable", Walking.MainVerifyResult(v, Json.Obj("""
            { "checked": [{ "id": "v", "result": "overstated" }], "correction": "", "answered": true, "found": "yes", "incomplete": true }
            """)));
    }

    [TestMethod(DisplayName = "P14: 核は合い、言い足しだけ外れた確かめの結果(overstated): 一本で歩いた確かめの問いを overstated で閉じ、外れた語句を残す")]
    public async Task SoloOverstated()
    {
        var store = Helpers.FreshStore();
        store.SaveQuestions([Helpers.Q(x => x with { Id = "solo0001", Track = "owner", Verify = true, Source = "stranger" })]);
        var answer = Json.Obj("""{ "answered": true, "found": "yes" }""");
        answer["checked"] = new JsonArray(new JsonObject
        {
            ["id"] = "solo0001",
            ["result"] = "overstated",
            ["note"] = "「現在まで引き延ばした」が言い過ぎ" + new string('。', 300),
        });
        var (_, head) = await WalkOnce(store, answer);
        // 一本のときも、自分の ID で checked に書かせる
        Assert.Contains("結果を checked に、この問いの ID(solo0001)で入れてください", head.Calls[0].Prompt);
        Assert.Contains("overstated: 核は合い、言い足しが外れていた", head.Calls[0].Prompt);
        var after = store.Questions()[0];
        Match("""{ "status": "answered", "verifyResult": "overstated" }""", after);
        Assert.IsNotNull(after.VerifyNote);
        Assert.StartsWith("「現在まで引き延ばした」が言い過ぎ", after.VerifyNote);
        Assert.AreEqual(Select.VerifyNoteMax, after.VerifyNote.Length);
    }

    [TestMethod(DisplayName = "P14: 核は合い、言い足しだけ外れた確かめの結果(overstated): 一本で歩いた確かめの問いが読めなかったら、見つからなかった回数が付き、点数は下がらない")]
    public async Task SoloUnreadable()
    {
        var store = Helpers.FreshStore();
        var debt = Helpers.Q(x => x with { Id = "solo0002", Track = "owner", Verify = true, Source = "stranger" });
        store.SaveQuestions([debt]);
        await WalkOnce(store, Json.Obj("""
            { "answered": false, "found": "partial", "checked": [{ "id": "solo0002", "result": "unreadable", "note": "" }] }
            """));
        var after = store.Questions()[0];
        Match("""{ "status": "open", "visits": 1, "misses": 1, "verifyResult": "unreadable" }""", after);
        Assert.AreEqual(Select.Score(debt), Select.Score(after));
    }

    [TestMethod(DisplayName = "P14: 核は合い、言い足しだけ外れた確かめの結果(overstated): 束ねた問いは overstated でも閉じ(外れと同じ)、外れた語句を残す。合うものに一行は残さない")]
    public async Task BatchOverstated()
    {
        var store = Helpers.FreshStore();
        static Question V(string id, double interest) => Helpers.Q(x => x with
        {
            Id = id,
            Track = "owner",
            Verify = true,
            Source = "stranger",
            Via = "fake:地質",
            Interest = interest,
            CreatedAt = $"2026-11-0{id[^1..]}T00:00:00Z",
        });
        store.SaveQuestions([V("main0001", 0.9), V("mate0002", 0.2), V("mate0003", 0.2)]);
        var (_, head) = await WalkOnce(store, Json.Obj("""
            { "answered": true, "found": "yes", "checked": [
              { "id": "main0001", "result": "holds", "note": "" },
              { "id": "mate0002", "result": "overstated", "note": "「必ず」が言い過ぎ" },
              { "id": "mate0003", "result": "holds", "note": "合っていた" } ] }
            """));
        Assert.Contains("合う / 核は合い言い足しが外れ / 外れ / 読めなかった", head.Calls[0].Prompt);
        Match("""{ "status": "answered", "verifyResult": "overstated", "verifyNote": "「必ず」が言い過ぎ", "visits": 1 }""", ById(store, "mate0002"));
        Assert.AreEqual(0, ById(store, "mate0002")?.Misses ?? 0);
        Match("""{ "status": "answered", "verifyResult": "holds" }""", ById(store, "mate0003"));
        Assert.IsNull(ById(store, "mate0003")?.VerifyNote);
        JsonEqual("""{ "mate0002": "overstated", "mate0003": "holds" }""", WalkedLog(store)?["batch"]);
    }

    [TestMethod(DisplayName = "P14: 核は合い、言い足しだけ外れた確かめの結果(overstated): 内省の借りの台帳で、言い足しだけ外れた借りを、核ごと外れた借りと分けて見せる")]
    public async Task LedgerSplitsOverstated()
    {
        var store = Helpers.FreshStore("a");
        static Question Closed(string id, string result, string? note) => Helpers.Q(x => x with
        {
            Id = id,
            Verify = true,
            Source = "stranger",
            Via = "fake:地質",
            Status = "answered",
            LastVisitedAt = "2026-11-09T00:00:00Z",
            CreatedAt = "2026-11-08T00:00:00Z",
            VerifyResult = result,
            VerifyNote = note,
        });
        store.SaveQuestions([
            .. store.Questions(),
            Closed("over0001", "overstated", "「現在まで」が言い過ぎ"),
            Closed("wrng0001", "wrong", "年が違う"),
            Closed("wrng0002", "wrong", null),
            Closed("hold0001", "holds", null),
        ]);
        var p = await ReflectPromptOf(store);
        Assert.Contains("結果の内訳: 合う 1 本・核は合い言い足しが外れ 1 本・外れ 2 本", p);
        Assert.Contains("[over0001] 答えた・核は合い言い足しが外れ(外れた語句: 「現在まで」が言い過ぎ)", p);
        Assert.Contains("[wrng0001] 答えた・外れ(", p);
        Assert.Contains("言い足しの例を集めるときは「外れ」と混ぜない", p);
    }
}
