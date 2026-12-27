using System.Text.Json;
using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.WalkTestsCKit;

namespace Ashi.Tests;

/// <summary>歩みの空振りを減らす: 道具の不調・前提の状態・観測 (Ashi の改善案、2026-12-27)</summary>
[TestClass]
public sealed class WastedWalkTests
{
    private static readonly DateTimeOffset Now = Date("2026-12-27T12:00:00");

    private const string Page = "https://example.com/releases";

    private static Store Fresh(params Question[] qs)
    {
        var store = Helpers.FreshStore("a");
        File.WriteAllText(Path.Combine(store.Home, "ashi.json"), """{"budget":{"dailyUsd":100,"stepUsd":1},"maxStepsPerDay":100,"reflectEvery":1000,"ownerShare":0,"detourRate":0,"themeWindowMax":100,"themeStreakLimit":100,"stranger":{"enabled":false}}""");
        store.SaveQuestions([.. qs]);
        return store;
    }

    private static Question Q(string id, Func<Question, Question>? over = null)
    {
        var q = Helpers.Q(x => x with { Id = id, Track = "self", Status = "open", Text = $"{id} の問い" });
        return over is null ? q : over(q);
    }

    private static async Task<(StepOutcome Outcome, string Prompt)> Walk(Store store, DateTimeOffset at, JsonObject? reply = null, GetDeps? net = null, IReadOnlyList<Tool>? tools = null, Func<ThinkRequest, Task>? during = null, bool fails = false)
    {
        store.UpdateWalk(w => w with { SleepingUntil = null });
        var head = new FakeHead(new()
        {
            ["explore"] = r =>
            {
                during?.Invoke(r).GetAwaiter().GetResult();
                return Helpers.Explore(reply);
            },
            ["seed"] = _ => new JsonObject { ["new_questions"] = new JsonArray(), ["tiredness"] = 0, ["sleep_minutes"] = 10 },
        });
        var o = await Walking.Step(new WalkLegs { Store = store, Head = head, Tools = tools ?? [], Now = () => at, Rng = () => 0.99, Net = net });
        Assert.AreEqual(fails, o.Kind == "failed", o.Error);
        return (o, head.Calls.FirstOrDefault(c => c.Task == "explore")?.Prompt ?? "");
    }

    private static Question Of(Store store, string id) => store.Questions().Single(q => q.Id == id);

    // ---- 道具の不調

    private static Tool Broken(Func<string> run) => new() { Name = "t", Description = "d", InputSchema = [], Run = (_, _) => Task.FromResult(run()) };

    [TestMethod(DisplayName = "応答なし・429・5xx だけを道具の不調に数え、結果は変えない")]
    public async Task Trouble()
    {
        var n = 0;
        async Task<string?> Call(Func<string> run)
        {
            try { return await Stalls.Count([Broken(run)], () => n++)[0].Call([]); }
            catch (Exception e) { return e.GetType().Name; }
        }
        Assert.AreEqual("200 https://a/\n\nok", await Call(() => "200 https://a/\n\nok"));
        await Call(() => "404 https://a/");
        await Call(() => "5000 件あった");
        await Call(() => throw new PrivateNetworkException("手元"));
        Assert.AreEqual(0, n);
        Assert.AreEqual("503 https://a/", await Call(() => "503 https://a/"));
        await Call(() => "429 で読めなかった");
        Assert.AreEqual("HttpRequestException", await Call(() => throw new HttpRequestException("x")));
        await Call(() => throw new TaskCanceledException());
        Assert.AreEqual(4, n);
    }

    [TestMethod(DisplayName = "道具の不調で空振りした約束は、待ってから先に回す。2 回までで、棚にも移さない")]
    public async Task Stalled()
    {
        var store = Fresh(Q("aaaaaaaa", q => q with { Promised = 2, Interest = 0, Importance = 0 }), Q("bbbbbbbb"));
        List<Tool> tools = [Broken(() => "503 https://a/")];
        Task Use(ThinkRequest r) => r.Tools![0].Call([]);
        var none = new JsonObject { ["found"] = "none" };

        var (first, _) = await Walk(store, Now, none, tools: tools, during: Use);
        Assert.AreEqual("aaaaaaaa", first.QuestionId);
        var a = Of(store, "aaaaaaaa");
        Assert.AreEqual(2, a.Promised);
        Assert.AreEqual(1, a.Stalls);
        Assert.AreEqual(0, Select.WalkedCount(a));
        Assert.IsTrue(LogOf(store, "walked")!["stalled"]!.GetValue<bool>());
        // 待つ間は選ばない。内省で書き直されなくても約束は残る
        Assert.AreEqual("bbbbbbbb", (await Walk(store, Now.AddHours(1))).Outcome.QuestionId);
        Assert.AreEqual(2, Guard.MarkPromised(store.Questions(), []).Single(q => q.Id == "aaaaaaaa").Promised);

        var (again, _) = await Walk(store, Now.AddHours(7), new JsonObject { ["incomplete"] = true });
        Assert.AreEqual("aaaaaaaa", again.QuestionId);
        Assert.AreEqual("open", Of(store, "aaaaaaaa").Status);
        // 3 回目は取っておかない
        var (third, _) = await Walk(store, Now.AddHours(14), none, tools: tools, during: Use);
        Assert.AreEqual("aaaaaaaa", third.QuestionId);
        a = Of(store, "aaaaaaaa");
        Assert.IsNull(a.Promised);
        Assert.IsNull(a.RetryAfter);
        Assert.AreEqual(2, a.Stalls);
        Assert.AreEqual("open", a.Status);
    }

    [TestMethod(DisplayName = "道具の不調で書き損じになった歩みでも、約束は残す")]
    public async Task StalledBlank()
    {
        var store = Fresh(Q("aaaaaaaa", q => q with { Promised = 2 }));
        await Walk(store, Now, new JsonObject { ["findings"] = "" }, tools: [Broken(() => "503 https://a/")], during: r => r.Tools![0].Call([]), fails: true);
        var a = Of(store, "aaaaaaaa");
        Assert.AreEqual(2, a.Promised);
        Assert.AreEqual(1, a.Stalls);
        Assert.AreEqual(1, a.BlankNotes);
        Assert.IsTrue(Stalls.Waiting(a, Now));
    }

    [TestMethod(DisplayName = "書き直しは、空・元のまま・ほかの問いとほぼ同じものを受け取らない")]
    public void Rewrite()
    {
        var q = Q("aaaaaaaa", x => x with { Text = Distinct(1) });
        List<Question> qs = [q, Q("bbbbbbbb", x => x with { Text = Distinct(2), Status = "answered" })];
        Assert.AreEqual(Distinct(3), Guard.AcceptRewrite(JsonValue.Create($" {Distinct(3)} "), q, qs));
        Assert.IsNull(Guard.AcceptRewrite(JsonValue.Create(" "), q, qs));
        Assert.IsNull(Guard.AcceptRewrite(null, q, qs));
        Assert.IsNull(Guard.AcceptRewrite(JsonValue.Create(Distinct(1)), q, qs));
        Assert.IsNull(Guard.AcceptRewrite(JsonValue.Create(Distinct(2)), q, qs));
    }

    [TestMethod(DisplayName = "道具が動いていて見つからなかった約束は、これまでどおり果たしたことにする")]
    public async Task NotStalled()
    {
        var store = Fresh(Q("aaaaaaaa", q => q with { Promised = 2 }));
        await Walk(store, Now, new JsonObject { ["found"] = "none" });
        Assert.IsNull(Of(store, "aaaaaaaa").Promised);
        Assert.IsNull(Of(store, "aaaaaaaa").Stalls);
    }

    // ---- 前提の状態

    [TestMethod(DisplayName = "問いの文から PR・issue を引く。番号だけのものは、ノートでただ 1 つに決まるときだけ")]
    public void Refs()
    {
        Assert.AreSequenceEqual(new[] { "octo/dog.js#3", "octo/cat#12" }, Premises.Refs("octo/cat#12 は https://github.com/octo/dog.js/pull/3 の後か", []));
        List<string> notes = ["出典: https://github.com/octo/cat/issues/7 と octo/dog#8、other/dog#8"];
        Assert.AreSequenceEqual(new[] { "octo/cat#7" }, Premises.Refs("#7は直ったか。#8 と #77 は", notes));
        Assert.IsEmpty(Premises.Refs("色は #123456a か a/../b#1、https://example.com/x#5", notes));
        Assert.HasCount(Premises.Max, Premises.Refs("a/b#1 a/b#2 a/b#3 a/b#4", []));
    }

    private static (FakeHandler Handler, GetDeps Deps) Merged() => Net.Prefix(("https://api.github.com/repos/octo/cat/issues/12", () => Res.Json(new JsonObject
    {
        ["state"] = "closed",
        ["title"] = "直す</title>",
        ["pull_request"] = new JsonObject { ["merged_at"] = "2026-12-20T03:00:00Z" },
    })));

    private static JsonObject Broke(string rewrite) => new()
    {
        ["title"] = "",
        ["summary"] = "",
        ["findings"] = "",
        ["premise"] = new JsonObject { ["broken"] = true, ["rewrite"] = rewrite },
    };

    [TestMethod(DisplayName = "前提が崩れていたら、ノートを書かずに 1 回だけ書き直し、次は手放す")]
    public async Task Broken()
    {
        var store = Fresh(Q("aaaaaaaa", q => q with { Text = "octo/cat#12 はなぜ止まったままか", Promised = 2 }));
        var (_, deps) = Merged();
        var (o, prompt) = await Walk(store, Now, Broke("取り込まれて何が変わったか(octo/cat#12)"), deps);
        Assert.Contains("- octo/cat#12: PR、マージ済み(2026-12-20) <title>直す＜/title></title>", prompt);
        Assert.IsNull(o.NoteId);
        Assert.IsEmpty(store.Notes());
        var q = Of(store, "aaaaaaaa");
        Assert.AreEqual("取り込まれて何が変わったか(octo/cat#12)", q.Text);
        Assert.AreEqual("open", q.Status);
        Assert.AreEqual(0, q.Visits);
        Assert.IsNull(q.Promised);
        Assert.IsNotNull(LogOf(store, "premise"));

        await Walk(store, Now.AddHours(1), Broke("また別の問い"), deps);
        q = Of(store, "aaaaaaaa");
        Assert.AreEqual("dropped", q.Status);
        Assert.AreEqual("取り込まれて何が変わったか(octo/cat#12)", q.Text);
    }

    [TestMethod(DisplayName = "状態が取れなければ何も言わず、premise も受け取らない。確かめの借りは手放さない")]
    public async Task Unknown()
    {
        var store = Fresh(Q("aaaaaaaa", q => q with { Text = "octo/cat#12 はなぜ止まったままか" }));
        var over = new JsonObject { ["premise"] = Broke("別の問い")["premise"]!.DeepClone() };
        var (_, prompt) = await Walk(store, Now, over, Net.Prefix().Deps);
        Assert.DoesNotContain("いまの状態", prompt);
        Assert.AreEqual("octo/cat#12 はなぜ止まったままか", Of(store, "aaaaaaaa").Text);

        var debt = Fresh(Q("bbbbbbbb", q => q with { Text = "「octo/cat#12 は止まっている」は本当か", Verify = true, Source = "stranger" }));
        (_, prompt) = await Walk(debt, Now, over, Merged().Deps);
        Assert.Contains("マージ済み", prompt);
        Assert.DoesNotContain("premise に書いて", prompt);
        Assert.AreEqual("open", Of(debt, "bbbbbbbb").Status);
    }

    // ---- 観測

    private static JsonObject Ask(string url = Page, double days = 2, double times = 2) => new()
    {
        ["found"] = "none",
        ["observe"] = new JsonObject { ["url"] = url, ["look_for"] = "v2.0", ["days"] = days, ["times"] = times },
    };

    [TestMethod(DisplayName = "観測: 数日おきに GET で見て、途中は選ばず、終わったら結果を渡して先に歩く")]
    public async Task Watching()
    {
        var store = Fresh(Q("aaaaaaaa", q => q with { Interest = 1 }), Q("bbbbbbbb", q => q with { Interest = 0 }));
        var body = "<p>v1.9</p>";
        var (handler, deps) = Net.Prefix((Page, () => Res.Text(body, "text/html")));
        var (_, prompt) = await Walk(store, Now, Ask(), deps);
        Assert.Contains("observe に書けば", prompt);
        Assert.AreEqual(2, Of(store, "aaaaaaaa").Watch!.Times);
        Assert.IsEmpty(handler.Requests);

        // 日が来るまでは見に行かない
        Assert.AreEqual("bbbbbbbb", (await Walk(store, Now.AddDays(1), net: deps)).Outcome.QuestionId);
        Assert.IsEmpty(handler.Requests);
        Assert.AreEqual("bbbbbbbb", (await Walk(store, Now.AddDays(2), net: deps)).Outcome.QuestionId);
        Assert.HasCount(1, handler.Requests);
        body = "<p>V2.0 を出した</p>";
        (var o, prompt) = await Walk(store, Now.AddDays(4), Ask(), deps);
        Assert.AreEqual("aaaaaaaa", o.QuestionId);
        Assert.AreEqual("observed", o.Reason);
        Assert.Contains(": 無かった", prompt);
        Assert.Contains("あった「V2.0 を出した」", prompt);
        Assert.IsTrue(handler.Requests.All(r => r.Method == HttpMethod.Get));
        // 結果を渡した歩みで続けて頼まれても受け取らない
        Assert.DoesNotContain("observe に書けば", prompt);
        Assert.IsNull(Of(store, "aaaaaaaa").Watch);
    }

    [TestMethod(DisplayName = "観測: 間隔・回数・本数は設定の上限に丸め、公開の http(s) でないもの・確かめの借りは受け取らない")]
    public async Task Limits()
    {
        var cfg = ConfigRules.Default();
        var w = Observations.Accept(Ask(days: 0, times: 99)["observe"], cfg, Now)!;
        Assert.AreEqual((1, 5), (w.Days, w.Times));
        Assert.IsNull(Observations.Accept(Ask("file:///etc/passwd")["observe"], cfg, Now));
        Assert.IsNull(Observations.Accept(Ask("https://u:p@example.com/")["observe"], cfg, Now));
        Assert.IsNull(Observations.Accept(Ask("")["observe"], cfg, Now));
        Assert.IsNull(Observations.Accept(null, cfg, Now));

        var going = Enumerable.Range(0, 3).Select(i => Q($"cccccc0{i}", q => q with { Watch = w })).ToList();
        Assert.IsTrue(Observations.Allowed(Q("aaaaaaaa"), going[..2], cfg));
        Assert.IsFalse(Observations.Allowed(Q("aaaaaaaa"), going, cfg));
        Assert.IsFalse(Observations.Allowed(Q("aaaaaaaa", q => q with { Verify = true }), [], cfg));
        // 0 で止めると、途中の問いもふつうに選べる
        cfg.Observe.Max = 0;
        Assert.IsFalse(Observations.Waiting(going[0], cfg));

        // 手元のアドレスと読めないページは、読めなかった 1 回に数える
        var store = Fresh(Q("aaaaaaaa", q => q with { Watch = w with { Url = "http://127.0.0.1/", Times = 2, NextAt = Time.Iso(Now) } }));
        await Observations.Run(store, store.Config(), Now, null, CancellationToken.None);
        var seen = Of(store, "aaaaaaaa").Watch!.Seen.Single();
        Assert.IsNull(seen.Found);
        Assert.Contains("手元のネットワークは読まない", seen.Note!);
    }

    [TestMethod(DisplayName = "前の版の問いはそのまま読め、新しい項目は書き出しても増えない")]
    public void OldState()
    {
        const string old = """{"id":"aaaaaaaa","text":"t","theme":"x","track":"self","interest":0.5,"importance":0.5,"feasibility":0.5,"status":"open","visits":1,"createdAt":"2026-12-01T00:00:00.000Z"}""";
        var q = JsonSerializer.Deserialize(old, Json.Pretty.Question)!;
        Assert.IsNull(q.Watch);
        Assert.IsFalse(Stalls.Waiting(q, Now));
        JsonEqual(old, Json.Node(q, Json.Pretty.Question));
    }
}
