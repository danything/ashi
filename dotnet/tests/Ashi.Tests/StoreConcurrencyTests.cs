using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>
/// 歩み・掃除・ニュース・メンション・画面の要求は別のスレッドで同じ状態ファイルを読んで直して書く (TS は 1 スレッド)。
/// 並べて回しても数が消えないか
/// </summary>
[TestClass]
public sealed class StoreConcurrencyTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-20T03:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    private static void Parallel(int n, Action<int> body) =>
        Task.WaitAll([.. Enumerable.Range(0, n).Select(i => Task.Run(() => body(i)))]);

    [TestMethod(DisplayName = "予算: 歩みの Charge と X の ChargeX を並べても、使った額と歩数が消えない")]
    public void ChargeInParallel()
    {
        var store = Helpers.FreshStore();
        var day = Time.LocalDay(Now);
        Parallel(200, i =>
        {
            if (i % 2 == 0) store.Charge(day, new Usage { CostUsd = 0.01, InputTokens = 10, OutputTokens = 1 }, step: true);
            else X.ChargeX(store, Now, 0.001, "reply");
        });
        var b = store.Budget(day);
        Assert.AreEqual(1.0, b.SpentUsd, 1e-9);
        Assert.AreEqual(100, b.Steps);
        Assert.AreEqual(1000, b.InputTokens);
        Assert.AreEqual(0.1, b.XUsd ?? 0, 1e-9);
        Assert.AreEqual(100, b.XReplies);
    }

    [TestMethod(DisplayName = "walk.json: 並べて直しても、どの直しも消えない")]
    public void UpdateWalkInParallel()
    {
        var store = Helpers.FreshStore();
        Parallel(200, i => store.UpdateWalk(w => i % 2 == 0
            ? w with { SelfWalks = (w.SelfWalks ?? 0) + 1 }
            : w with { CrawlRequests = [.. w.CrawlRequests, $"c{i}"] }));
        var walk = store.Walk();
        Assert.AreEqual(100, walk.SelfWalks);
        Assert.HasCount(100, walk.CrawlRequests);
    }

    [TestMethod(DisplayName = "X: ストリームで届いたメンションと返事の片づけを並べても、返事待ちが消えず、同じメンションを 2 回積まない")]
    public void StreamAndSettleInParallel()
    {
        var store = Helpers.FreshStore();
        store.SaveXAccount(new XAccount { UserId = "ashi-id", Username = "ashi", ConnectedAt = Time.Iso(Now) });
        store.SaveConversations([new XConversation { Id = "c0", Messages = [], Pending = ["old"], LastAt = Time.Iso(Now) }]);
        static string Line(int i) => Json.Stringify(new JsonObject
        {
            ["data"] = new JsonObject
            {
                ["event_type"] = "post.reply.create",
                ["payload"] = new JsonObject
                {
                    ["id"] = $"21033000000000{i % 50:D5}",
                    ["text"] = "@ashi こんにちは",
                    ["author_id"] = "u9",
                    ["conversation_id"] = "c1",
                },
            },
        });
        var accepted = 0;
        Parallel(101, i =>
        {
            if (i == 100) X.Settle(store, "c0", ["old"]);
            else if (XStream.AcceptStreamEvent(store, Line(i), Now)) Interlocked.Increment(ref accepted);
        });
        Assert.AreEqual(50, accepted);
        var convs = store.Conversations();
        Assert.IsEmpty(convs.Single(c => c.Id == "c0").Pending);
        var c1 = convs.Single(c => c.Id == "c1");
        Assert.HasCount(50, c1.Pending);
        Assert.HasCount(50, c1.Messages);
    }

    [TestMethod(DisplayName = "弾かれたこと: 並べて積んでも回数が消えない")]
    public async Task RaiseBlockersInParallel()
    {
        var store = Helpers.FreshStore();
        await Task.WhenAll(Enumerable.Range(0, 100).Select(i => Task.Run(() => Blockers.RaiseBlocker(
            store, "fetch", new Blockage { Key = $"fetch:h{i % 2}", Title = "t", Remedy = "r" }, Now, _ => Task.CompletedTask))));
        var all = store.Blockers();
        Assert.AreEqual(50, all["fetch:h0"].Count);
        Assert.AreEqual(50, all["fetch:h1"].Count);
    }
}

[TestClass]
public sealed class WalkerWakeTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod(DisplayName = "Walker: 1 歩の後、眠りに入る前に来た Wake を取りこぼさない")]
    public async Task WakeBeforeSleep()
    {
        var store = Helpers.FreshStore();
        store.UpdateWalk(w => w with { Paused = new Paused { At = "2026-12-20T00:00:00.000Z", By = "test" } });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        Walker? walker = null;
        var kinds = new List<string>();
        walker = new Walker(new WalkLegs { Store = store, Head = new FakeHead([]) }, o =>
        {
            kinds.Add(o.Kind);
            // 1 歩を終えて、まだ眠りに入っていないところで起こす (止めているので 30 分眠るはず)
            if (kinds.Count == 1) walker!.Wake();
            else cts.Cancel();
        });
        var run = walker.Run(cts.Token);
        Assert.AreSame(run, await Task.WhenAny(run, Task.Delay(5_000, TestContext.CancellationToken)));
        Assert.AreSequenceEqual(new[] { "paused", "paused" }, kinds);
    }
}
