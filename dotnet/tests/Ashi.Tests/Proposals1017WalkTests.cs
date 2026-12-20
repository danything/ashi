using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/proposals-1017.test.ts のうち、walk.ts の関数 (mainVerifyResult) を通す部分</summary>
[TestClass]
public sealed class Proposals1017WalkTests
{
    [TestMethod(DisplayName = "確かめの問いの結果を、checked・訂正・答え・見つからなかったから決める")]
    public void MainVerifyResultFromOutput()
    {
        var v = Helpers.Q(x => x with { Id = "v", Verify = true });
        Assert.AreEqual("wrong", Walking.MainVerifyResult(v, Json.Obj("""
            { "checked": [{ "id": "v", "result": "wrong" }], "correction": "", "answered": true, "found": "yes" }
            """)));
        Assert.AreEqual("wrong", Walking.MainVerifyResult(v, Json.Obj("""
            { "checked": [], "correction": "違った", "answered": true, "found": "yes" }
            """)));
        Assert.AreEqual("holds", Walking.MainVerifyResult(v, Json.Obj("""
            { "checked": [], "correction": "", "answered": true, "found": "yes" }
            """)));
        Assert.AreEqual("unreadable", Walking.MainVerifyResult(v, Json.Obj("""
            { "checked": [], "correction": "", "answered": false, "found": "none" }
            """)));
    }
}
