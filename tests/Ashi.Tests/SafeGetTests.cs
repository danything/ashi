using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>外を読む下回り (SafeGet) の、転送と名前引きの守り</summary>
[TestClass]
public sealed class SafeGetTests
{
    public TestContext TestContext { get; set; } = null!;

    private static readonly Dictionary<string, string> Key = new() { ["authorization"] = "Bearer k" };

    [TestMethod(DisplayName = "転送で別の先 (scheme・host・port) へ移ったら、鍵 (authorization) を外す。同じ先なら付けたまま")]
    public async Task DropsAuthorizationOnCrossHostRedirect()
    {
        var h = new FakeHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/a" => Res.Redirect("https://api.example.com/b"),
            "/b" => Res.Redirect("http://api.example.com/c"),
            "/c" => Res.Redirect("https://other.example/d"),
            _ => Res.Text("ok"),
        });
        var r = await Tools.SafeGet("https://api.example.com/a", Net.Cfg(1000), new GetDeps { Handler = h, Resolve = Net.PublicResolve }, Key, ct: TestContext.CancellationToken);
        Assert.AreEqual("ok", r.Body);
        var auth = h.Requests.Select(q => q.Headers.Authorization?.ToString()).ToList();
        Assert.AreSequenceEqual(new string?[] { "Bearer k", "Bearer k", null, null }, auth);
    }

    private static Resolve Dns(string address, List<string>? asked = null) => host =>
    {
        asked?.Add(host);
        return Task.FromResult<IReadOnlyList<string>>([address]);
    };

    /// <summary>手元の DNS では feed.example だけが家の中のアドレスに引かれる</summary>
    private static Task<IReadOnlyList<string>> SplitDns(string host) =>
        Task.FromResult<IReadOnlyList<string>>([host == "feed.example" ? "10.0.0.4" : host == "inside.example" ? "10.0.0.5" : "93.184.216.34"]);

    [TestMethod(DisplayName = "FeedGet: 手元の DNS が家の中を指す足跡は、公開の DNS で引き直して読む。頭の fetch_url は止めたまま")]
    public async Task FeedGetUsesPublicDns()
    {
        var h = new FakeHandler(req => req.RequestUri!.Host == "1.1.1.1"
            ? Res.Text("""{"Status":0,"Answer":[{"name":"feed.example","type":5,"data":"cdn.example."},{"name":"cdn.example","type":1,"data":"93.184.216.34"}]}""", "application/dns-json")
            : Res.Text("ok"));
        var deps = new GetDeps { Handler = h, Resolve = SplitDns };
        var r = await Tools.FeedGet("https://feed.example/rss.xml", Net.Cfg(1000), deps, TestContext.CancellationToken);
        Assert.AreEqual("ok", r.Body);
        Assert.AreSequenceEqual(new[] { "https://1.1.1.1/dns-query?name=feed.example&type=A", "https://feed.example/rss.xml" }, h.Hits);
        await Assert.ThrowsExactlyAsync<PrivateNetworkException>(() =>
            Tools.FetchUrlTool(Net.Cfg(1000), deps).Call(new System.Text.Json.Nodes.JsonObject { ["url"] = "https://feed.example/rss.xml" }));
    }

    [TestMethod(DisplayName = "FeedGet: 公開の DNS の答えも手元なら止める。答えが無くても止める。IP で書かれた宛先と、手元に引かれない宛先は引き直さない")]
    public async Task FeedGetStillChecksAddresses()
    {
        var h = new FakeHandler(_ => Res.Text("ok"));
        foreach (var address in new[] { "10.0.0.4", "127.0.0.1", "169.254.169.254", "::1" })
            await Assert.ThrowsExactlyAsync<PrivateNetworkException>(() => Tools.FeedGet(
                "https://feed.example/", Net.Cfg(1000), new GetDeps { Handler = h, Resolve = SplitDns, PublicResolve = Dns(address) }, TestContext.CancellationToken));
        await Assert.ThrowsExactlyAsync<PrivateNetworkException>(() => Tools.FeedGet(
            "https://feed.example/", Net.Cfg(1000),
            new GetDeps { Handler = h, Resolve = SplitDns, PublicResolve = _ => Task.FromResult<IReadOnlyList<string>>([]) }, TestContext.CancellationToken));
        var asked = new List<string>();
        var deps = new GetDeps { Handler = h, Resolve = SplitDns, PublicResolve = Dns("93.184.216.34", asked) };
        await Assert.ThrowsExactlyAsync<PrivateNetworkException>(() => Tools.FeedGet("http://10.0.0.4/", Net.Cfg(1000), deps, TestContext.CancellationToken));
        Assert.IsEmpty(h.Requests);
        await Tools.FeedGet("https://other.example/", Net.Cfg(1000), deps, TestContext.CancellationToken);
        Assert.IsEmpty(asked);
    }

    [TestMethod(DisplayName = "FeedGet: 転送先が足跡と別のホストなら公開の DNS では引かず、手元なら止める")]
    public async Task FeedGetRedirectToInside()
    {
        var h = new FakeHandler(_ => Res.Redirect("https://inside.example/secret"));
        var asked = new List<string>();
        await Assert.ThrowsExactlyAsync<PrivateNetworkException>(() => Tools.FeedGet(
            "https://feed.example/rss.xml", Net.Cfg(1000),
            new GetDeps { Handler = h, Resolve = SplitDns, PublicResolve = Dns("93.184.216.34", asked) }, TestContext.CancellationToken));
        Assert.AreSequenceEqual(new[] { "feed.example" }, asked);
        Assert.HasCount(1, h.Requests);
    }

    [TestMethod(DisplayName = "確かめた後で名前の答えが手元に変わっても (DNS rebinding)、つなぐ直前に引き直して止める")]
    public async Task RebindingIsStoppedAtConnect()
    {
        // 確かめる段では公開のアドレスを返し、つなぐ段の本物の名前引きでは localhost が 127.0.0.1 になる
        var e = await Assert.ThrowsAsync<HttpRequestException>(() =>
            Tools.SafeGet("http://localhost:9/", Net.Cfg(1000), new GetDeps { Resolve = Net.PublicResolve }, ct: TestContext.CancellationToken));
        Assert.IsInstanceOfType<PrivateNetworkException>(e.InnerException);
    }
}
