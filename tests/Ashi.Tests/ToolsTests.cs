using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

[TestClass]
public sealed partial class ToolsTests
{
    private static async Task<Exception> Rejects(Func<Task> f)
    {
        try { await f(); }
        catch (Exception e) { return e; }
        Assert.Fail("投げなかった");
        throw new InvalidOperationException();
    }

    private static Task<IReadOnlyList<string>> Resolve(string host) =>
        Task.FromResult<IReadOnlyList<string>>(host == "inside.example" ? ["10.0.0.5"] : ["93.184.216.34"]);

    [TestMethod(DisplayName = "isPrivateAddress")]
    [DataRow("127.0.0.1", true)]
    [DataRow("10.43.0.1", true)]
    [DataRow("192.168.1.1", true)]
    [DataRow("172.20.0.1", true)]
    [DataRow("169.254.169.254", true)]
    [DataRow("100.64.0.1", true)]
    [DataRow("::1", true)]
    [DataRow("fd00::1", true)]
    [DataRow("fe80::1", true)]
    [DataRow("::ffff:127.0.0.1", true)]
    [DataRow("::ffff:7f00:1", true)]
    [DataRow("::ffff:a9fe:a9fe", true)]
    [DataRow("::ffff:808:808", false)]
    [DataRow("64:ff9b::7f00:1", true)]
    [DataRow("64:ff9b::808:808", false)]
    [DataRow("64:ff9b:1::1", true)]
    [DataRow("2002:7f00:1::", true)]
    [DataRow("2002:808:808::1", false)]
    [DataRow("fec0::1", true)]
    [DataRow("::7f00:1", true)]
    [DataRow("::", true)]
    [DataRow("ff02::1", true)]
    [DataRow("not-an-ip", true)]
    [DataRow("8.8.8.8", false)]
    [DataRow("2001:4860:4860::8888", false)]
    public void IsPrivateAddress(string ip, bool want) => Assert.AreEqual(want, Tools.IsPrivateAddress(ip));

    [TestMethod(DisplayName = "assertPublicUrl: http(s) の公開先だけ通す")]
    public async Task AssertPublicUrl()
    {
        Assert.AreEqual("example.com", (await Tools.AssertPublicUrl("https://example.com/a", Resolve)).Host);
        await Rejects(() => Tools.AssertPublicUrl("file:///etc/passwd", Resolve));
        Assert.Contains("手元", (await Rejects(() => Tools.AssertPublicUrl("http://inside.example/", Resolve))).Message);
        Assert.Contains("手元", (await Rejects(() => Tools.AssertPublicUrl("http://127.0.0.1:3000/", Resolve))).Message);
        Assert.Contains("手元", (await Rejects(() => Tools.AssertPublicUrl("http://[::1]/", Resolve))).Message);
        Assert.Contains("認証", (await Rejects(() => Tools.AssertPublicUrl("https://u:p@example.com/", Resolve))).Message);
    }

    private static readonly Config Cfg = Net.Cfg(1000);

    [TestMethod(DisplayName = "fetch_url: GET だけで読み、HTML を文字にする")]
    public async Task FetchUrlGet()
    {
        var h = new FakeHandler(_ => Res.Text("<html><script>x()</script><p>こんにちは &amp; さようなら</p></html>", "text/html"));
        var output = await Tools.FetchUrlTool(Cfg, new GetDeps { Handler = h, Resolve = Resolve }).Call(new JsonObject { ["url"] = "https://example.com/" });
        Assert.Contains("こんにちは & さようなら", output);
        Assert.DoesNotContain("x()", output);
        Assert.AreEqual(HttpMethod.Get, h.Requests[0].Method);
    }

    [TestMethod(DisplayName = "fetch_url: 手元への転送は追わない")]
    public async Task FetchUrlRedirect()
    {
        var h = new FakeHandler(_ => Res.Redirect("http://inside.example/admin"));
        var e = await Rejects(() => Tools.FetchUrlTool(Cfg, new GetDeps { Handler = h, Resolve = Resolve }).Call(new JsonObject { ["url"] = "https://example.com/" }));
        Assert.Contains("手元", e.Message);
    }

    [TestMethod(DisplayName = "fetch_url: GitHub のコード検索の 401 は、弾かれたことに積まず、鍵無しで読める道を示す")]
    public async Task CodeSearchNeedsToken()
    {
        var (_, deps) = Net.Prefix(("https://api.github.com/", () => Res.Text("""{"message":"Requires authentication"}""", "application/json", 401)));
        var blocked = 0;
        var watch = new FetchWatch { Blocked = (_, _) => blocked++, Ok = _ => { } };
        var tool = Tools.FetchUrlTool(Net.Cfg(1000), deps, watch);
        var search = await tool.Call(new JsonObject { ["url"] = "https://api.github.com/search/code?q=x" });
        Assert.StartsWith("401 https://api.github.com/search/code?q=x", search);
        Assert.Contains("raw.githubusercontent.com", search);
        Assert.DoesNotContain("raw.githubusercontent.com", await tool.Call(new JsonObject { ["url"] = "https://api.github.com/user" }));
        Assert.AreEqual(0, blocked);
    }

    [TestMethod(DisplayName = "fetch_url: PDF の文字を読む (.NET で足した。unpdf の代わりの PdfPig)")]
    public async Task FetchUrlPdf()
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4).AddText("Fur seals sleep", 12, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
        builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4).AddText("with one hemisphere", 12, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
        var pdf = builder.Build();
        var h = new FakeHandler(_ => Res.Bytes(pdf, "application/pdf"));
        var output = await Tools.FetchUrlTool(Cfg, new GetDeps { Handler = h, Resolve = Resolve }).Call(new JsonObject { ["url"] = "https://example.com/a.pdf" });
        Assert.AreEqual("200 https://example.com/a.pdf\n\n(PDF 2 ページ)\n\nFur seals sleep\nwith one hemisphere", output);
    }

    [TestMethod(DisplayName = "htmlToText: style と script を落とす")]
    public void HtmlDropsStyle() => Assert.AreEqual("本文", Tools.HtmlToText("<style>a{}</style><div>本文</div>"));

    [GeneratedRegex("<[a-z/!]", RegexOptions.IgnoreCase)]
    private static partial Regex TagStart();

    [TestMethod(DisplayName = "htmlToText: 消したあとの継ぎ目にできるタグも残さない")]
    public void HtmlSeams()
    {
        foreach (var input in new[]
        {
            "<scr<script>ipt>alert(1)</script>",
            "<<script>script>alert(1)",
            "<scr<script>x</script>ipt>alert(1)</script>本文",
            "<<<b>b>b>本文",
        })
            Assert.IsFalse(TagStart().IsMatch(Tools.HtmlToText(input)), input);
        Assert.AreEqual("", Tools.HtmlToText("<scr<script>x</script>ipt>本文</script>"));
    }

    [TestMethod(DisplayName = "htmlToText: 閉じずに終わるタグや script も落とす")]
    public void HtmlUnclosed()
    {
        Assert.AreEqual("本文", Tools.HtmlToText("本文<script"));
        Assert.AreEqual("本文", Tools.HtmlToText("本文<script>alert(1)"));
        Assert.AreEqual("本文", Tools.HtmlToText("本文<div class="));
    }

    [TestMethod(DisplayName = "htmlToText: 実体参照は本文の文字として戻す")]
    public void HtmlEntities() => Assert.AreEqual("1 < 2 &amp; 3", Tools.HtmlToText("<p>1 &lt; 2 &amp;amp; 3</p>"));

    [TestMethod(DisplayName = "noteTools: ノートを探して読む。id の形が違えば読まない")]
    public async Task NoteToolsSearchAndRead()
    {
        var store = Helpers.FreshStore();
        store.AddNote(new Note { Id = "abcdef12", Title = "星の名前", Theme = "天文", QuestionId = "q", Summary = "ベテルギウス", CreatedAt = "" },
            "# 星の名前\n\nアラビア語由来が多い");
        var tools = Tools.NoteTools(store);
        var search = tools[0];
        var read = tools[1];
        Assert.Contains("abcdef12", await search.Call(new JsonObject { ["query"] = "アラビア" }));
        Assert.Contains("アラビア語", await read.Call(new JsonObject { ["id"] = "abcdef12" }));
        Assert.Contains("無い", await read.Call(new JsonObject { ["id"] = "../walk" }));
    }

    [TestMethod(DisplayName = "searchNotes: 語を並べても当たり、題と要約に多く当たるものが上に来る。古いノートにも届く")]
    public void SearchNotes()
    {
        var store = Helpers.FreshStore();
        void Add(string id, string title, string summary, string body, string at) =>
            store.AddNote(new Note { Id = id, Title = title, Theme = id == "aaaaaaa3" ? "天文" : "稼働表", QuestionId = "q", Summary = summary, CreatedAt = at }, body);
        Add("aaaaaaa1", "稼働表と偽装請負", "稼働表は指揮命令の証拠になりうる", "告示37号", "2026-08-01T00:00:00Z");
        Add("aaaaaaa2", "つながらない権利", "フランスの法制度", "稼働表には触れない", "2026-09-25T00:00:00Z");
        Add("aaaaaaa3", "星の名前", "アラビア語由来", "天文", "2026-09-25T00:00:00Z");
        var hits = Tools.SearchNotes(store, "稼働表 偽装請負 裁判例").Select(n => n.Id).ToList();
        Assert.AreEqual("aaaaaaa1", hits[0]);
        Assert.Contains("aaaaaaa2", hits);
        Assert.DoesNotContain("aaaaaaa3", hits);
        Assert.IsEmpty(Tools.SearchNotes(store, "  "));
    }
}
