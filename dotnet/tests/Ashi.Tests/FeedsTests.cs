using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

[TestClass]
public sealed class FeedsTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string Rss = """
        <?xml version="1.0"?><rss><channel>
        <item><title>k3s を Talos に移す</title><link>https://doany.io/posts/talos/</link><guid>https://doany.io/posts/talos/</guid>
        <description><![CDATA[<p>USB を焼いた &amp; ドリルを 6 回</p>]]></description><pubDate>Sat, 12 Sep 2026 00:00:00 GMT</pubDate></item>
        <item><title>Forgejo に移した</title><link>https://doany.io/posts/forgejo/</link><description>Actions の課金が止まった</description></item>
        </channel></rss>
        """;

    private const string Atom = """<feed><entry><title>Atom の記事</title><link href="https://example.com/a"/><id>tag:a</id><summary>要約</summary></entry></feed>""";

    [TestMethod(DisplayName = "parseFeed: RSS と Atom の記事を読む")]
    public void ParseFeed()
    {
        var items = Feeds.ParseFeed(Rss);
        Assert.HasCount(2, items);
        Assert.AreEqual("https://doany.io/posts/talos/", items[0].Key);
        Assert.AreEqual("k3s を Talos に移す", items[0].Title);
        Assert.AreEqual("USB を焼いた & ドリルを 6 回", items[0].Body);
        Assert.AreEqual("https://doany.io/posts/forgejo/", items[1].Key);
        var a = Feeds.ParseFeed(Atom)[0];
        Assert.AreEqual("tag:a", a.Key);
        Assert.AreEqual("https://example.com/a", a.Url);
        Assert.AreEqual("要約", a.Body);
    }

    private static JsonObject Ev(string type, JsonObject payload) =>
        new() { ["id"] = "1", ["created_at"] = "", ["repo"] = new JsonObject { ["name"] = "5ym/x" }, ["type"] = type, ["payload"] = payload };

    [TestMethod(DisplayName = "describeGithubEvent: push・スター・PR を文にし、興味の薄いものは落とす")]
    public void Github()
    {
        Assert.AreEqual("5ym/x に push: 直した", Feeds.DescribeGithubEvent(Ev("PushEvent", new JsonObject
        {
            ["commits"] = new JsonArray(new JsonObject { ["message"] = "直した\n\n詳細" }),
        })));
        Assert.AreEqual("5ym/x にスターを付けた", Feeds.DescribeGithubEvent(Ev("WatchEvent", [])));
        Assert.IsNull(Feeds.DescribeGithubEvent(Ev("DeleteEvent", [])));
    }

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

    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-09-24T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    private static string? NoEnv(string _) => null;

    private static string Results(List<CrawlResult> r) =>
        string.Join(";", r.Select(x => $"{x.Id}:{x.Added}{(x.Error is null ? "" : ":" + x.Error)}"));

    [TestMethod(DisplayName = "crawlRequested: 頼まれた足跡を読み、新しいものだけ材料にする")]
    [Ignore("blockers 待ち")]
    public async Task Crawl()
    {
        var store = WithFeeds();
        var (_, deps) = Net.Exact(
            ("https://doany.io/rss.xml", () => Res.Text(Rss, "application/rss+xml")),
            ("https://api.github.com/users/5ym/events/public?per_page=100", () => Res.Json(JsonNode.Parse("""
                [{"id":"9","type":"WatchEvent","created_at":"","repo":{"name":"cilium/cilium"},"payload":{}}]
                """))));
        var r = await Feeds.CrawlRequested(store, ["blog", "gh", "unknown"], Now, deps, NoEnv, ct: TestContext.CancellationToken);
        Assert.AreEqual("blog:2;gh:1", Results(r));
        Assert.AreSequenceEqual(new[] { "k3s を Talos に移す", "Forgejo に移した", "GitHub の動き(1 件)" }, store.Sources().Select(s => s.Title).ToList());
        Assert.Contains("cilium/cilium にスター", store.SourceBody(store.Sources()[2].Id) ?? "");

        // 間隔の下限に届かないうちは読まない
        Assert.IsEmpty(await Feeds.CrawlRequested(store, ["blog"], Now.AddHours(1), deps, NoEnv, ct: TestContext.CancellationToken));
        // 空けたら読むが、同じ記事は取り込まない
        var later = await Feeds.CrawlRequested(store, ["blog"], Now.AddHours(7), deps, NoEnv, ct: TestContext.CancellationToken);
        Assert.AreEqual("blog:0", Results(later));
        Assert.HasCount(3, store.Sources());
    }

    [TestMethod(DisplayName = "crawlRequested: X は鍵が無ければ失敗として残し、間隔は空ける")]
    [Ignore("blockers 待ち")]
    public async Task XWithoutKey()
    {
        var store = WithFeeds();
        var (h, deps) = Net.Exact();
        var r = await Feeds.CrawlRequested(store, ["x"], Now, deps, NoEnv, ct: TestContext.CancellationToken);
        Assert.Contains("X_BEARER_TOKEN", r[0].Error ?? "");
        Assert.IsEmpty(h.Hits);
        Assert.Contains("X_BEARER_TOKEN", store.FeedStates()["x"].LastError ?? "");
        Assert.Contains("失敗", Feeds.FeedStatus(store, Now));
    }

    [TestMethod(DisplayName = "crawlRequested: GitHub のイベントは fetch.maxBytes を超えても切らずに読む")]
    [Ignore("blockers 待ち")]
    public async Task GithubBig()
    {
        var store = WithFeeds();
        var big = new string('x', 300_000);
        var (_, deps) = Net.Exact(("https://api.github.com/users/5ym/events/public?per_page=100", () => Res.Json(new JsonArray(new JsonObject
        {
            ["id"] = "1",
            ["type"] = "WatchEvent",
            ["created_at"] = "",
            ["repo"] = new JsonObject { ["name"] = "a/b" },
            ["payload"] = new JsonObject { ["note"] = big },
        }))));
        Assert.AreEqual("gh:1", Results(await Feeds.CrawlRequested(store, ["gh"], Now, deps, NoEnv, ct: TestContext.CancellationToken)));
        Assert.IsFalse(store.Blockers().ContainsKey("feed:github"));
    }

    [TestMethod(DisplayName = "crawlRequested: X を止めている(x.enabled が false)ときは X の足跡を読まず、頭にも見せない")]
    public async Task XDisabled()
    {
        var store = Helpers.FreshStore("a");
        store.WriteText("ashi.json", """{"feeds":[{"id":"x","kind":"x","target":"someone"}]}""");
        var (h, deps) = Net.Exact();
        Assert.IsEmpty(await Feeds.CrawlRequested(store, ["x"], Now, deps, k => k == "X_BEARER_TOKEN" ? "t" : null, ct: TestContext.CancellationToken));
        Assert.IsEmpty(h.Hits);
        Assert.AreEqual("(登録されていない)", Feeds.FeedStatus(store, Now));
    }

    [TestMethod(DisplayName = "Forgejo: 動きを文にする")]
    public void ForgejoDescribe()
    {
        Assert.AreEqual("doa/todoroku に push: 車検証 QR を直す", Feeds.DescribeForgejoActivity(new JsonObject
        {
            ["id"] = 1,
            ["op_type"] = "commit_repo",
            ["repo"] = new JsonObject { ["full_name"] = "doa/todoroku" },
            ["content"] = """{"Commits":[{"Message":"車検証 QR を直す\n\n詳細"}]}""",
        }));
        Assert.AreEqual("doa/x に PR: PR の題", Feeds.DescribeForgejoActivity(new JsonObject
        {
            ["id"] = 2,
            ["op_type"] = "create_pull_request",
            ["repo"] = new JsonObject { ["full_name"] = "doa/x" },
            ["content"] = "12|PR の題",
        }));
        Assert.IsNull(Feeds.DescribeForgejoActivity(new JsonObject { ["id"] = 3, ["op_type"] = "delete_branch" }));
    }

    private static Store ForgejoStore()
    {
        var store = Helpers.FreshStore();
        store.WriteText("ashi.json", """{"feeds":[{"id":"fj","kind":"forgejo","target":"info"}]}""");
        return store;
    }

    [TestMethod(DisplayName = "Forgejo: 人が決めたクラスタの中の宛先は読み、鍵を付け、転送は追わない")]
    [Ignore("blockers 待ち")]
    public async Task ForgejoTrusted()
    {
        var store = ForgejoStore();
        var seen = new List<(string Url, string? Auth)>();
        var h = new FakeHandler(req =>
        {
            seen.Add((req.RequestUri!.AbsoluteUri, req.Headers.TryGetValues("authorization", out var v) ? v.First() : null));
            return Res.Json(JsonNode.Parse("""[{"id":7,"op_type":"create_repo","repo":{"full_name":"doa/ashi"}}]"""));
        });
        // プライベートアドレスに引けても、頭の fetch_url と違って止めない
        var deps = new GetDeps { Handler = h, Resolve = _ => Task.FromResult<IReadOnlyList<string>>(["10.43.0.9"]) };
        string? Env(string k) => k switch { "FORGEJO_URL" => "http://forgejo-web.forgejo.svc:3000/", "FORGEJO_TOKEN" => "t", _ => null };
        var r = await Feeds.CrawlRequested(store, ["fj"], Time.Now(), deps, Env, _ => Task.CompletedTask, TestContext.CancellationToken);
        Assert.AreEqual("fj:1", Results(r));
        Assert.AreEqual("http://forgejo-web.forgejo.svc:3000/api/v1/users/info/activities/feeds?limit=50&only-performed-by=true", seen[0].Url);
        Assert.AreEqual("token t", seen[0].Auth);
        Assert.AreEqual("Forgejo の動き(1 件)", store.Sources()[0].Title);

        var store2 = ForgejoStore();
        var redirect = new GetDeps { Handler = new FakeHandler(_ => Res.Redirect("https://evil.example/")) };
        var r2 = await Feeds.CrawlRequested(store2, ["fj"], Time.Now(), redirect, Env, _ => Task.CompletedTask, TestContext.CancellationToken);
        Assert.Contains("転送", r2[0].Error ?? "");
    }

    [TestMethod(DisplayName = "Forgejo: 鍵が無ければ付け方つきで知らせる")]
    [Ignore("blockers 待ち")]
    public async Task ForgejoNoKey()
    {
        var store = ForgejoStore();
        var sent = new List<string>();
        await Feeds.CrawlRequested(store, ["fj"], Time.Now(), new GetDeps(), NoEnv, t =>
        {
            sent.Add(t);
            return Task.CompletedTask;
        }, TestContext.CancellationToken);
        Assert.Contains("forgejo-token", sent[0]);
    }
}
