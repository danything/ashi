using System.Buffers.Text;
using System.Text;
using System.Text.Json.Nodes;
using Ashi.Web;

namespace Ashi.Tests;

[TestClass]
public sealed class AuthTests
{
    private static readonly Dictionary<string, string?> Env = new()
    {
        ["SESSION_SECRET"] = "golden-secret-0123456789abcdef-0123456789",
        ["ENTRA_TENANT_ID"] = "tenant-1",
        ["ENTRA_CLIENT_ID"] = "client-1",
        ["ENTRA_CLIENT_SECRET"] = "s",
    };

    private static Auth Make(Dictionary<string, string?>? over = null)
    {
        var env = new Dictionary<string, string?>(Env);
        foreach (var (k, v) in over ?? []) env[k] = v;
        return new Auth(k => env.GetValueOrDefault(k), () => new HttpClient());
    }

    private static JsonObject Ok(DateTimeOffset now) => new()
    {
        ["aud"] = "client-1",
        ["tid"] = "tenant-1",
        ["nonce"] = "n",
        ["exp"] = now.ToUnixTimeMilliseconds() / 1000.0 + 600,
        ["oid"] = "user-1",
        ["name"] = "持ち主",
        ["preferred_username"] = "info@doany.io",
        ["roles"] = new JsonArray("admin"),
    };

    private static JsonObject With(JsonObject o, string k, JsonNode? v)
    {
        var c = (JsonObject)o.DeepClone();
        c[k] = v;
        return c;
    }

    [TestMethod(DisplayName = "Cookie は Bun 版と同じ形 (入れ替えてもログインが切れない)")]
    public void SealMatchesBun()
    {
        var g = Golden.Read("core/seal.json");
        var auth = Make(new() { ["SESSION_SECRET"] = g["secret"]!.GetValue<string>() });
        foreach (var v in g["values"]!.AsArray())
        {
            Assert.AreEqual(v!["token"]!.GetValue<string>(), auth.Seal(v["value"]!.DeepClone()));
            Golden.AssertSame(v["value"], auth.Unseal(v["token"]!.GetValue<string>()), "unseal");
        }
        var s = g["session"]!;
        var now = DateTimeOffset.FromUnixTimeMilliseconds(s["now"]!.GetValue<long>());
        var (token, _) = auth.SessionToken(new SessionUser("user-1", "持ち主", null), now);
        Assert.AreEqual(s["token"]!.GetValue<string>(), token);
        var resolved = auth.ResolveSession(s["token"]!.GetValue<string>(), now.AddHours(1));
        Assert.IsNotNull(resolved);
        Assert.AreEqual("user-1", resolved.Sub);
    }

    [TestMethod(DisplayName = "書き換えられた値は読まない")]
    public void Forged()
    {
        var auth = Make();
        var t = auth.Seal(new JsonObject { ["a"] = 1 });
        var parts = t.Split('.');
        var forged = $"{Base64Url.EncodeToString(Encoding.UTF8.GetBytes("{\"a\":2}"))}.{parts[1]}";
        Assert.IsNull(auth.Unseal(forged));
        Assert.IsNull(auth.Unseal($"{parts[0]}.x"));
        Assert.IsNull(auth.Unseal(null));
        Assert.IsNull(Make(new() { ["SESSION_SECRET"] = "short" }).Unseal(t));
    }

    [TestMethod(DisplayName = "期限が切れたら無効")]
    public void Expires()
    {
        var auth = Make();
        var (token, _) = auth.SessionToken(new SessionUser("s", "n", null), DateTimeOffset.FromUnixTimeMilliseconds(0));
        var resolved = auth.ResolveSession(token, DateTimeOffset.FromUnixTimeMilliseconds(1000));
        Assert.IsNotNull(resolved);
        Assert.AreEqual("s", resolved.Sub);
        Assert.IsNull(auth.ResolveSession(token, DateTimeOffset.FromUnixTimeMilliseconds(13 * 3_600_000L)));
    }

    [TestMethod(DisplayName = "テナント・宛先・nonce・期限・ロールを確かめる")]
    public void Admit()
    {
        var auth = Make();
        var now = DateTimeOffset.UtcNow;
        var ok = Ok(now);
        Assert.AreEqual(new SessionUser("user-1", "持ち主", "info@doany.io"), auth.Admit(ok, "n", now));
        Assert.ThrowsExactly<AuthException>(() => auth.Admit(With(ok, "tid", "other"), "n", now));
        Assert.ThrowsExactly<AuthException>(() => auth.Admit(With(ok, "aud", "other"), "n", now));
        Assert.Contains("nonce", Assert.ThrowsExactly<AuthException>(() => auth.Admit(ok, "other", now)).Message);
        Assert.Contains("期限", Assert.ThrowsExactly<AuthException>(() => auth.Admit(With(ok, "exp", 1), "n", now)).Message);
        Assert.Contains("admin", Assert.ThrowsExactly<AuthException>(() => auth.Admit(With(ok, "roles", new JsonArray()), "n", now)).Message);
    }

    [TestMethod(DisplayName = "ENTRA_ROLE を空にするとテナントの全員")]
    public void EmptyRole()
    {
        var now = DateTimeOffset.UtcNow;
        var ok = Ok(now);
        ok.Remove("roles");
        Assert.AreEqual("user-1", Make(new() { ["ENTRA_ROLE"] = "" }).Admit(ok, "n", now).Sub);
    }

    [TestMethod(DisplayName = "state は同じ文字のときだけ通す (空は通さない)")]
    public void SameState()
    {
        Assert.IsTrue(Ashi.Web.AuthEndpoints.SameState("abc", "abc"));
        Assert.IsFalse(Ashi.Web.AuthEndpoints.SameState("abd", "abc"));
        Assert.IsFalse(Ashi.Web.AuthEndpoints.SameState("ab", "abc"));
        Assert.IsFalse(Ashi.Web.AuthEndpoints.SameState("", ""));
        Assert.IsFalse(Ashi.Web.AuthEndpoints.SameState(null, "abc"));
    }

    [TestMethod(DisplayName = "戻り先は同じサイトの中だけ")]
    public void SafeTo()
    {
        Assert.AreEqual("/notes", Auth.SafeTo("/notes"));
        Assert.AreEqual("/", Auth.SafeTo("//evil.example"));
        Assert.AreEqual("/", Auth.SafeTo("/\\evil.example"));
        Assert.AreEqual("/", Auth.SafeTo("https://evil.example"));
        Assert.AreEqual("/", Auth.SafeTo(null));
        Assert.AreEqual("/", Auth.SafeTo("/\t/evil.example"));
        Assert.AreEqual("/", Auth.SafeTo("/\n/evil.example"));
    }
}
