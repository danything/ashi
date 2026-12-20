using System.Text.Json.Nodes;
using Ashi.Web;
using Ashi.Web.Ui;

namespace Ashi.Tests;

[TestClass]
public sealed class FlashTests
{
    private static Auth Make(string? secret) =>
        new(k => k == "SESSION_SECRET" ? secret : null, () => new HttpClient());

    [TestMethod]
    public void 短い結果はそのまま封をする()
    {
        var auth = Make("flash-secret-0123456789abcdef-0123456789");
        var value = Kit.SealFlash(auth, "/settings", new JsonObject { ["saved"] = true, ["message"] = "保存した" });
        var back = auth.Unseal(value)!;
        Assert.AreEqual("/settings", back["path"]!.GetValue<string>());
        Assert.AreEqual("保存した", back["data"]!["message"]!.GetValue<string>());
    }

    [TestMethod]
    public void 長すぎる結果は長い文を切って収める()
    {
        var auth = Make("flash-secret-0123456789abcdef-0123456789");
        var data = new JsonObject
        {
            ["ok"] = true,
            ["count"] = 3,
            ["message"] = "短い",
            ["errors"] = new JsonArray("あ" + new string('い', 4000), "う"),
        };
        var value = Kit.SealFlash(auth, "/settings", data);
        Assert.IsLessThanOrEqualTo(Kit.FlashMax, value.Length);
        var back = auth.Unseal(value)!["data"]!.AsObject();
        // 数や真偽と短い文は残り、長い文だけが切られる
        Assert.IsTrue(back["ok"]!.GetValue<bool>());
        Assert.AreEqual(3, back["count"]!.GetValue<int>());
        Assert.AreEqual("短い", back["message"]!.GetValue<string>());
        var cut = back["errors"]![0]!.GetValue<string>();
        Assert.StartsWith("あい", cut);
        Assert.EndsWith("…", cut);
        // 元の結果は書き換えない
        Assert.AreEqual(4001, data["errors"]![0]!.GetValue<string>().Length);
    }

    [TestMethod]
    public void 封ができるかは_SESSION_SECRET_だけで決まる()
    {
        Assert.IsTrue(Make("flash-secret-0123456789abcdef-0123456789").CanSeal());
        Assert.IsFalse(Make(null).CanSeal());
        Assert.IsFalse(Make("short").CanSeal());
    }
}
