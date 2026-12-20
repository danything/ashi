using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/news.test.ts のうち、guard の関数を直接呼ぶ部分</summary>
[TestClass]
public sealed class NewsGuardTests
{
    [TestMethod(DisplayName = "印だけの文は直前の主張と合わせて 1 本にし、断った文は拾わない")]
    public void MarkOnlySentence()
    {
        var got = Guard.MarkedClaims([
            "ハキリアリは、菌を枯らす葉を運ばなくなる回避学習をするらしい。うろ覚えだけど。確かめたことにしないでおくね。",
        ]);
        Assert.AreSequenceEqual(
            new[] { "ハキリアリは、菌を枯らす葉を運ばなくなる回避学習をするらしい。うろ覚えだけど。" },
            got);
    }
}
