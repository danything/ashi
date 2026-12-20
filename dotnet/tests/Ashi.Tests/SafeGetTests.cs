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

    [TestMethod(DisplayName = "確かめた後で名前の答えが手元に変わっても (DNS rebinding)、つなぐ直前に引き直して止める")]
    public async Task RebindingIsStoppedAtConnect()
    {
        // 確かめる段では公開のアドレスを返し、つなぐ段の本物の名前引きでは localhost が 127.0.0.1 になる
        var e = await Assert.ThrowsAsync<HttpRequestException>(() =>
            Tools.SafeGet("http://localhost:9/", Net.Cfg(1000), new GetDeps { Resolve = Net.PublicResolve }, ct: TestContext.CancellationToken));
        Assert.IsInstanceOfType<PrivateNetworkException>(e.InnerException);
    }
}
