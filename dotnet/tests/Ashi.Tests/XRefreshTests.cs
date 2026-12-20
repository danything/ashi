using System.Net;
using System.Text;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>X のトークンの更新 (refresh token は 1 回使うと無効になる)</summary>
[TestClass]
public sealed class XRefreshTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-20T03:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    private sealed class Api(Store store) : HttpMessageHandler
    {
        public int Refreshes;
        public int BadAuth;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/oauth2/token", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref Refreshes);
                await Task.Delay(100, cancellationToken);
                // 更新の途中で、別の係がメンションの位置を進める
                store.UpdateXAccount(a => a! with { LastMentionId = "m9" });
                return Json("""{"access_token":"a2","refresh_token":"r2","expires_in":7200}""");
            }
            if (request.Headers.Authorization?.Parameter != "a2") Interlocked.Increment(ref BadAuth);
            return Json("""{"data":{}}""");
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    [TestMethod(DisplayName = "期限切れに 2 本が同時に当たっても更新は 1 回で、間に進んだ lastMentionId を巻き戻さない")]
    public async Task RefreshOnceWithoutRollingBack()
    {
        var store = Helpers.FreshStore();
        store.SaveXAccount(new XAccount
        {
            UserId = "u",
            Username = "ashi",
            AccessToken = "a1",
            RefreshToken = "r1",
            ExpiresAt = Time.Iso(Now.AddMinutes(-1)),
            ConnectedAt = Time.Iso(Now),
            LastMentionId = "m1",
        });
        var api = new Api(store);
        using var http = new HttpClient(api);
        Func<string, string?> env = k => k switch { "X_CLIENT_ID" => "id", "X_CLIENT_SECRET" => "secret", _ => null };
        await Task.WhenAll(
            Task.Run(() => X.Call(store, HttpMethod.Get, "users/me", null, Now, env, http)),
            Task.Run(() => X.Call(store, HttpMethod.Get, "users/me", null, Now, env, http)));
        Assert.AreEqual(1, api.Refreshes);
        Assert.AreEqual(0, api.BadAuth);
        var a = store.XAccount();
        Assert.IsNotNull(a);
        Assert.AreEqual("a2", a.AccessToken);
        Assert.AreEqual("r2", a.RefreshToken);
        Assert.AreEqual("m9", a.LastMentionId);
    }
}
