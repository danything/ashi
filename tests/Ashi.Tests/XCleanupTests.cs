using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.XTest;

namespace Ashi.Tests;

/// <summary>tests/x-cleanup.test.ts</summary>
[TestClass]
public sealed class XCleanupTests
{
    private static readonly DateTimeOffset Now = Date("2026-09-25T12:00:00Z");

    private static readonly string Archive = "window.YTD.tweets.part0 = " + Json.Stringify(JsonNode.Parse("""
        [
          { "tweet": { "id_str": "1", "created_at": "Sat Aug 09 10:00:00 +0000 2026", "full_text": "エンコードが終わりました: A" } },
          { "tweet": { "id_str": "2", "created_at": "Fri Aug 08 10:00:00 +0000 2026", "full_text": "エンコードが終わりました: B" } },
          { "tweet": { "id_str": "3", "created_at": "Thu Sep 25 13:00:00 +0000 2026", "full_text": "Ashi の投稿(つないだ後)" } },
          { "tweet": { "id_str": "4", "created_at": "Sat Aug 09 10:00:00 +0000 2026", "full_text": "残しておく" } }
        ]
        """));

    private static void Connect(Store store) => store.SaveXAccount(new XAccount
    {
        UserId = "u",
        Username = "DoanyBot",
        AccessToken = "at",
        RefreshToken = "rt",
        ExpiresAt = Time.Iso(Now.AddMilliseconds(3600_000)),
        ConnectedAt = "2026-09-25T01:39:25Z",
    });

    [TestMethod(DisplayName = "parseArchive: つないだ後の投稿と、残すものを外す")]
    public void ParseArchive() =>
        Assert.AreSequenceEqual(new[] { "1", "2" },
            XCleanupLeg.ParseArchive(Archive, Date("2026-09-25T01:39:25Z"), new HashSet<string> { "4" }));

    [TestMethod(DisplayName = "parseArchive: tweets.js の形でなければ断る")]
    public void ParseArchiveRejects()
    {
        var e = Assert.ThrowsExactly<FormatException>(() => XCleanupLeg.ParseArchive("hello", Now, new HashSet<string>()));
        Assert.Contains("tweets.js", e.Message);
    }

    [TestMethod(DisplayName = "runCleanup: 50 件ずつ消し、404 は消えたものとして数え、429 ならそこで止めて次に回す")]
    public async Task RunCleanupBatches()
    {
        var store = Helpers.FreshStore();
        Connect(store);
        var ids = Enumerable.Range(1, 60).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        XCleanupLeg.StartCleanup(store, ids, Now);
        var n = 0;
        var f = new FakeX(_ =>
        {
            n++;
            return n == 2 ? FakeX.Text("gone", 404) : FakeX.Json("""{"data":{"deleted":true}}""");
        });
        var r = await XCleanupLeg.RunCleanup(store, Now, Env, f.Client);
        Assert.AreEqual(new CleanupResult(49, 10), r);
        Assert.AreEqual("DELETE tweets/1", $"{f.Calls[0].Method} {f.Calls[0].Url.Replace("https://api.x.com/2/", "", StringComparison.Ordinal)}");
        var c = store.XCleanup();
        Assert.IsNotNull(c);
        Assert.AreEqual(49, c.Deleted);
        Assert.AreEqual(60, c.Total);

        var limited = new FakeX(_ => FakeX.Text("too many", 429));
        Assert.AreEqual(new CleanupResult(0, 10), await XCleanupLeg.RunCleanup(store, Now, Env, limited.Client));
        Assert.Contains("429", store.XCleanup()?.LastError ?? "");
    }

    [TestMethod(DisplayName = "runCleanup: 残高不足(402)は消せなかったにせず次に回し、403 だけ消せなかったに入れる。やり直しで残りに戻す")]
    public async Task RunCleanupPermanent()
    {
        var store = Helpers.FreshStore();
        Connect(store);
        XCleanupLeg.StartCleanup(store, ["1", "2", "3"], Now);
        var broke = new FakeX(_ => FakeX.Text("credits", 402));
        Assert.AreEqual(new CleanupResult(0, 3), await XCleanupLeg.RunCleanup(store, Now, Env, broke.Client));
        Assert.IsEmpty(store.XCleanup()?.Failed ?? ["?"]);

        var forbidden = new FakeX(r => r.Url.EndsWith("/1", StringComparison.Ordinal)
            ? FakeX.Text("no", 403)
            : FakeX.Json("""{"data":{"deleted":true}}"""));
        Assert.AreEqual(new CleanupResult(2, 0), await XCleanupLeg.RunCleanup(store, Now, Env, forbidden.Client));
        Assert.AreSequenceEqual(new[] { "1" }, store.XCleanup()?.Failed ?? []);

        XCleanupLeg.RetryFailed(store);
        var c = store.XCleanup();
        Assert.IsNotNull(c);
        Assert.AreSequenceEqual(new[] { "1" }, c.Remaining);
        Assert.IsEmpty(c.Failed);
    }

    [TestMethod(DisplayName = "runCleanup: Ashi の投稿は消さない")]
    public async Task KeepAshiPosts()
    {
        var store = Helpers.FreshStore();
        Connect(store);
        store.SaveConversations([
            new XConversation
            {
                Id = "c",
                Pending = [],
                LastAt = "",
                Messages = [new XMessage { Id = "keep", AuthorId = "u", Username = "DoanyBot", Text = "はじめまして", At = "", ByAshi = true }],
            },
        ]);
        XCleanupLeg.StartCleanup(store, ["keep", "old"], Now);
        var f = new FakeX(_ => FakeX.Json("""{"data":{"deleted":true}}"""));
        await XCleanupLeg.RunCleanup(store, Now, Env, f.Client);
        Assert.AreSequenceEqual(new[] { "https://api.x.com/2/tweets/old" }, f.Calls.Select(c => c.Url).ToList());
        Assert.IsEmpty(store.XCleanup()?.Remaining ?? ["?"]);
    }
}
