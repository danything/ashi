using System.Globalization;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

[TestClass]
public sealed class NewsTests
{
    public TestContext TestContext { get; set; } = null!;

    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-09-26T12:00:00+09:00", CultureInfo.InvariantCulture);

    private static string Rss(params (string Title, string Date)[] items) =>
        $"<?xml version=\"1.0\"?><rss><channel>{string.Concat(items.Select(i => $"<item><title>{i.Title}</title><pubDate>{i.Date}</pubDate></item>"))}</channel></rss>";

    [TestMethod(DisplayName = "ニュースの見出しを目にしておく: 見出しを読み、間隔が来るまでは読み直さない")]
    public async Task Refresh()
    {
        var store = Helpers.FreshStore();
        var h = new FakeHandler(_ => Res.Text(Rss(("台風26号 沖縄に接近へ", "Sat, 26 Sep 2026 11:49:54 +0900")), "application/xml"));
        var deps = new GetDeps { Handler = h, Resolve = Net.PublicResolve };
        var r = await News.RefreshNews(store, Now, deps, TestContext.CancellationToken);
        Assert.IsNotNull(r);
        Assert.AreEqual("台風26号 沖縄に接近へ", r.Items[0].Title);
        Assert.IsNull(await News.RefreshNews(store, Now.AddHours(1), deps, TestContext.CancellationToken));
        Assert.HasCount(2, h.Requests); // 配信元 2 つを 1 回ずつ
    }

    [TestMethod(DisplayName = "ニュースの見出しを目にしておく: 数日で忘れる。同じ見出しは重ねない")]
    public void Merge()
    {
        var items = News.MergeNews(
            [
                new NewsItem { Title = "古い話", At = "2026-09-20T00:00:00Z", Source = "nhk.or.jp" },
                new NewsItem { Title = "台風", At = "2026-09-25T00:00:00Z", Source = "nhk.or.jp" },
            ],
            [new NewsItem { Title = "台風", At = "2026-09-25T00:00:00Z", Source = "yahoo.co.jp" }],
            Now,
            new NewsConfig { KeepDays = 3 });
        Assert.AreSequenceEqual(new[] { "台風" }, items.Select(x => x.Title).ToList());
    }

    [TestMethod(DisplayName = "ニュースの見出しを目にしておく: 見出しが無ければ、目にしていないと見せる (話すときの部分は chat 待ち)")]
    public void EmptyBlock() => Assert.Contains("ニュースは目にしていない", News.NewsBlock([]));
}
