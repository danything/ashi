using Ashi.Web;

namespace Ashi.Tests;

[TestClass]
public sealed class BodySizeTests
{
    [TestMethod]
    public void adapter_bunと同じ書き方で読む()
    {
        Assert.AreEqual(512 * 1024, BodySize.Parse(null));
        Assert.AreEqual(50L * 1024 * 1024, BodySize.Parse("50M"));
        Assert.AreEqual(1536, BodySize.Parse("1.5k"));
        Assert.AreEqual(1000, BodySize.Parse("1000"));
        Assert.IsNull(BodySize.Parse("Infinity"));
        Assert.ThrowsExactly<ArgumentException>(() => BodySize.Parse("50MB"));
        Assert.ThrowsExactly<ArgumentException>(() => BodySize.Parse("0.1"));
        // 空 (BODY_SIZE_LIMIT=) も adapter-bun と同じく起動で落とす (bytes_env は undefined だけを既定にし、"" は形の誤り)
        Assert.ThrowsExactly<ArgumentException>(() => BodySize.Parse(""));
    }
}
