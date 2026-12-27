using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.WalkTestsCKit;

namespace Ashi.Tests;

/// <summary>よそ者との会話の対照と、考えを動かした話 (Ashi の改善案、2026-12-27)</summary>
[TestClass]
public sealed class ContrastTests
{
    private static readonly DateTimeOffset Now = Date("2026-12-27T12:00:00");

    private const string Self = "私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。";

    private static FakeHead Head(JsonObject? reflect = null) => new(new()
    {
        ["explore"] = _ => Helpers.Explore(),
        ["dialogue"] = _ => new JsonObject { ["reply"] = "なるほど。" },
        ["dialogue-final"] = _ => new JsonObject { ["reply"] = "またね", ["takeaway"] = "t" },
        ["reflect"] = _ => With(new JsonObject { ["diary"] = "d", ["self"] = Self }, reflect),
    });

    private static async Task<FakeHead> Reflect(Store store, int n, JsonObject? reflect = null)
    {
        var w = store.Walk();
        store.SaveWalk(w with { Steps = w.LastReflectStep + 4, SleepingUntil = null });
        var head = Head(reflect);
        var stranger = new FakeHead(new() { ["stranger"] = _ => new JsonObject { ["reply"] = "話をしよう" } });
        await Walking.Step(new WalkLegs { Store = store, Head = head, Tools = [], Now = () => Now.AddHours(n), Rng = () => 0.99, Stranger = stranger });
        return head;
    }

    private static string Config(int blindEvery) =>
        $$$"""{"budget":{"dailyUsd":100,"stepUsd":1},"maxStepsPerDay":100,"stranger":{"turns":2,"blindEvery":{{{blindEvery}}}}}""";

    [TestMethod(DisplayName = "既定では、どの会話にも自己記述を渡す (前後で比べる数字を変えない)")]
    public async Task Default()
    {
        Assert.AreEqual(0, ConfigRules.Default().Stranger.BlindEvery);
        var store = Helpers.FreshStore("a");
        store.SaveSelf(Self, Now);
        var head = await Reflect(store, 0);
        Assert.IsTrue(head.Calls.Where(c => c.Task.StartsWith("dialogue", StringComparison.Ordinal)).All(c => c.System.Contains(Self, StringComparison.Ordinal)));
        Assert.IsNull(store.RecentDialogues(1).Single().Blind);
        Assert.IsNull(store.Walk().StrangerTalks);
    }

    [TestMethod(DisplayName = "blindEvery 回に 1 回だけ自己記述を渡さず、会話とログに残す")]
    public async Task EverySecond()
    {
        var store = Helpers.FreshStore("a");
        File.WriteAllText(Path.Combine(store.Home, "ashi.json"), Config(2));
        store.SaveSelf(Self, Now);
        await Reflect(store, 0);
        var second = await Reflect(store, 8);
        await Reflect(store, 16);
        Assert.AreSequenceEqual(new bool?[] { null, true, null }, store.RecentDialogues(5).Select(d => d.Blind).ToList());
        var talked = second.Calls.Where(c => c.Task.StartsWith("dialogue", StringComparison.Ordinal)).ToList();
        Assert.IsNotEmpty(talked);
        Assert.IsTrue(talked.All(c => !c.System.Contains(Self, StringComparison.Ordinal) && c.System.Contains(Stranger.BlindSelf, StringComparison.Ordinal)));
        // 内省には自己記述を渡す
        Assert.Contains(Self, second.Calls.First(c => c.Task == "reflect").System);
        Assert.HasCount(1, store.RecentLog(100).Where(e => e.Event == "stranger" && e["blind"] is not null).ToList());
    }

    private static Dialogue D(int day, bool? blind, int patterns, int about, string model = "m") => new()
    {
        At = At($"2026-12-{day:00}T09:00:00"),
        Model = model,
        Field = "数学",
        Blind = blind,
        PatternsByReply = [new ReplyPatterns { Reply = 1, Hits = [new WordCount { Word = "型", Count = patterns }] }],
        AboutSelf = [.. Enumerable.Range(0, about).Select(Distinct)],
    };

    [TestMethod(DisplayName = "比べるのは、渡さない会話を始めてからの、同じ相手のモデルの会話だけ")]
    public async Task Compare()
    {
        Assert.IsNull(Guard.CompareStrangers([]));
        Assert.IsNull(Guard.CompareStrangers([D(2, true, 1, 1), D(1, null, 1, 1)]));
        List<Dialogue> ds = [D(1, null, 9, 9), D(2, true, 9, 9, "前のモデル"), D(3, true, 1, 0), D(4, null, 4, 2), D(5, null, 2, 1), D(6, true, 0, 1)];
        var c = Guard.CompareStrangers([.. ds.AsEnumerable().Reverse()])!;
        Assert.AreEqual(new TalkRate(2, 0.5, 0.5), c.Blind);
        Assert.AreEqual(new TalkRate(2, 3, 1.5), c.Sighted);

        var store = Helpers.FreshStore("a");
        File.WriteAllText(Path.Combine(store.Home, "ashi.json"), """{"stranger":{"enabled":false}}""");
        foreach (var d in ds) store.AppendDialogue(d);
        var prompt = (await Reflect(store, 0)).Calls.First(x => x.Task == "reflect").Prompt;
        Assert.Contains("自己記述を渡さなかった会話(対照): 2 本、1 本あたり型の言葉 0.5 回・自分について言ったこと 0.5 件。同じ時期の渡した会話: 2 本、1 本あたり型の言葉 3.0 回", prompt);
    }

    [TestMethod(DisplayName = "内省で、考えを動かした話を ID で指すと、1 本だけ確かめの借りに積む")]
    public async Task Moved()
    {
        var store = Helpers.FreshStore("a");
        File.WriteAllText(Path.Combine(store.Home, "ashi.json"), """{"budget":{"dailyUsd":100,"stepUsd":1},"stranger":{"enabled":false}}""");
        store.AppendDialogue(D(1, null, 0, 0) with { Accepted = [Distinct(1), Distinct(2)] });
        store.AppendDialogue(D(2, null, 0, 0) with { Field = "料理", Accepted = [Distinct(3)] });
        var moved = new JsonObject { ["moved_by"] = new JsonArray("m9", "m1", "m2") };
        var head = await Reflect(store, 0, moved);
        Assert.Contains($"[m2] {Distinct(1)} / [m3] {Distinct(2)}", head.Calls.First(c => c.Task == "reflect").Prompt);
        var q = store.Questions().Single(x => x.VerifyKind == "moved");
        Assert.IsTrue(q.Verify);
        Assert.AreEqual("m:料理", q.Via);
        Assert.StartsWith($"「{Distinct(3)}」は本当か", q.Text);
        var log = LogOf(store, "reflected")!;
        Assert.HasCount(2, log["moved"]!.AsArray());
        Assert.AreEqual(q.Id, log["movedQuestion"]!.GetValue<string>());

        // もう積んだ話は飛ばし、次の 1 本を積む。何も指さなければ積まない
        await Reflect(store, 8, moved);
        Assert.HasCount(2, store.Questions().Where(x => x.VerifyKind == "moved").ToList());
        await Reflect(store, 16);
        Assert.HasCount(2, store.Questions().Where(x => x.VerifyKind == "moved").ToList());
    }
}
