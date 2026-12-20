using System.Text.Json.Nodes;
using Ashi.Legs;

namespace Ashi.Tests;

[TestClass]
public sealed class ArchiveTests
{
    private static readonly Ashi.Core.Config Cfg = Net.Cfg(100_000);
    private const string Page = "https://www.jftc.go.jp/freelancelaw_2024/";

    private static JsonObject In(string url) => new() { ["url"] = url };

    [TestMethod(DisplayName = "archived_copy: いちばん新しい写しを id_ の形で読み、写しが読めたら知らせる")]
    public async Task Latest()
    {
        var (h, deps) = Net.Prefix(
            ("https://archive.org/wayback/available", () => Res.Json(JsonNode.Parse("""
                {"archived_snapshots":{"closest":{"available":true,"status":"200","timestamp":"20260908071455"}}}
                """))),
            ("https://web.archive.org/web/20260908071455id_/", () => Res.Text("<html><body><h1>フリーランス法</h1></body></html>", "text/html; charset=utf-8")));
        var copied = new List<string>();
        var output = await Archive.ArchiveTool(Cfg, deps, copied.Add).Call(In(Page));
        Assert.Contains("写し 2026-09-08", output);
        Assert.Contains("フリーランス法", output);
        Assert.AreEqual($"https://web.archive.org/web/20260908071455id_/{Page}", h.Hits[1]);
        Assert.AreSequenceEqual(new[] { "www.jftc.go.jp" }, copied);
    }

    [TestMethod(DisplayName = "archived_copy: 写しが無ければ WARP の検索先を返し、片づけない")]
    public async Task NoCopy()
    {
        var (_, deps) = Net.Prefix(("https://archive.org/wayback/available", () => Res.Json(JsonNode.Parse("""{"archived_snapshots":{}}"""))));
        var copied = new List<string>();
        var output = await Archive.ArchiveTool(Cfg, deps, copied.Add).Call(In(Page));
        Assert.Contains("warp.ndl.go.jp", output);
        Assert.IsEmpty(copied);
    }

    [TestMethod(DisplayName = "archived_copy: available API が空なら CDX で引き直す")]
    public async Task Cdx()
    {
        var (h, deps) = Net.Prefix(
            ("https://archive.org/wayback/available", () => Res.Json(JsonNode.Parse("""{"archived_snapshots":{}}"""))),
            ("https://web.archive.org/cdx/", () => Res.Json(JsonNode.Parse("""[["timestamp"],["20260825010722"],["20260921114442"]]"""))),
            ("https://web.archive.org/web/20260921114442id_/", () => Res.Text("中小企業庁", "text/plain")));
        var output = await Archive.ArchiveTool(Cfg, deps).Call(In("https://www.chusho.meti.go.jp/"));
        Assert.Contains("写し 2026-09-21", output);
        Assert.Contains("中小企業庁", output);
        Assert.HasCount(3, h.Hits);
    }

    [TestMethod(DisplayName = "archived_copy: URL でないものは読まない")]
    public async Task NotUrl()
    {
        var (h, deps) = Net.Prefix();
        Assert.AreEqual("http と https だけ", await Archive.ArchiveTool(Cfg, deps).Call(In("file:///etc/passwd")));
        Assert.IsEmpty(h.Hits);
    }

    [TestMethod(DisplayName = "archived_copy: 日付の形")]
    public void Date() => Assert.AreEqual("2026-09-08", Archive.SnapshotDate("20260908071455"));
}
