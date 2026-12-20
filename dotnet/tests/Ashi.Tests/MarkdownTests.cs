using Ashi.Web.Ui;

namespace Ashi.Tests;

[TestClass]
public sealed class MarkdownTests
{
    [TestMethod]
    public void 生のHTMLは字にし危ないリンクと外の画像は出さない()
    {
        var output = Markdown.Md("<script>alert(1)</script>\n\n[a](javascript:alert(1)) [b](https://example.com) ![x](https://t.example/p.png)");
        Assert.DoesNotContain("<script>", output);
        Assert.Contains("&lt;script&gt;", output);
        Assert.DoesNotContain("javascript:", output);
        Assert.Contains("href=\"https://example.com\"", output);
        Assert.DoesNotContain("<img", output);
    }

    [TestMethod]
    public void 改行はbrにし表と打ち消し線とリンクの自動化を効かせる()
    {
        var output = Markdown.Md("a\nb\n\n| x | y |\n|---|---|\n| 1 | 2 |\n\n~~消す~~ https://example.com/p");
        Assert.Contains("<br", output);
        Assert.Contains("<table>", output);
        Assert.Contains("<del>消す</del>", output);
        Assert.Contains("href=\"https://example.com/p\"", output);
    }

    [TestMethod]
    public void 内のリンクは新しいタブにしない()
    {
        var output = Markdown.Md("[n](/notes/1) [e](https://example.com)");
        Assert.Contains("<a href=\"/notes/1\">n</a>", output);
        Assert.Contains("target=\"_blank\"", output);
    }

    [TestMethod]
    public void 他のホストへ飛ぶ道はリンクにしない()
    {
        // ブラウザは /\ を // と読むので、どちらも別のホストになる
        var output = Markdown.Md("[a](//evil.example) [b](/\\evil.example)");
        Assert.DoesNotContain("<a ", output);
    }
}
