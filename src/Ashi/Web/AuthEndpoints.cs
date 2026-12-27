using Ashi.Core;

namespace Ashi.Web;

/// <summary>ログインの入口・Entra からの戻り・ログアウト (routes/auth・logout)</summary>
public static class AuthEndpoints
{
    public static void Map(WebApplication app, Auth auth)
    {
        app.MapGet("/auth/login", (HttpContext ctx) =>
        {
            if (!auth.Configured()) return Error(503, "Entra ID のログインが設定されていません");
            // 裏の読み込みと先読みでは始めない (使わない Cookie が残る)。画面の入れ替え (htmx) は App.cs の門がブラウザで開き直させる
            if (!Opening(ctx.Request)) return Error(401, "login required");
            var (url, pending) = auth.StartLogin($"{Origin(ctx)}/auth/callback", Auth.SafeTo(First(ctx, "to")));
            ctx.Response.Cookies.Append(Auth.LoginCookie(pending.State), auth.Seal(auth.PendingNode(pending)), new CookieOptions
            {
                Path = "/auth",
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = IsHttps(ctx),
                MaxAge = TimeSpan.FromSeconds(600),
            });
            return Status303(url);
        });

        app.MapGet("/auth/callback", async (HttpContext ctx) =>
        {
            // Entra は断ったときも state を返す
            var pending = Auth.PendingOf(auth.Unseal(ctx.Request.Cookies[Auth.LoginCookie(First(ctx, "state") ?? "")]));
            if (pending is not null) ctx.Response.Cookies.Delete(Auth.LoginCookie(pending.State), Deleted(ctx, "/auth"));
            if (!string.IsNullOrEmpty(First(ctx, "error")))
                return Error(400, $"認可が中断されました: {First(ctx, "error_description") ?? First(ctx, "error")}");
            var code = First(ctx, "code");
            if (string.IsNullOrEmpty(code)) return Error(400, "認可コードがありません");
            if (pending is null || !SameState(First(ctx, "state"), pending.State))
                return Error(400, "state が一致しません。もう一度ログインしてください");
            SessionUser user;
            try
            {
                user = await auth.FinishLogin(code, $"{Origin(ctx)}/auth/callback", pending, Time.Now(), ctx.RequestAborted);
            }
            catch (AuthException e)
            {
                return Error(403, e.Message);
            }
            var (token, expires) = auth.SessionToken(user, Time.Now());
            ctx.Response.Cookies.Append(Auth.SessionCookie, token, new CookieOptions
            {
                Path = "/",
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = IsHttps(ctx),
                Expires = expires,
            });
            return Status303(pending.To);
        });

        app.MapPost("/logout", (HttpContext ctx) =>
        {
            ctx.Response.Cookies.Delete(Auth.SessionCookie, Deleted(ctx, "/"));
            return Status303("/login");
        });
    }

    /// <summary>人が画面を開いた要求か。ヘッダーを送らない古いブラウザは通す</summary>
    private static bool Opening(HttpRequest req) =>
        req.Headers["Sec-Fetch-Mode"].ToString() is "" or "navigate" && !req.Headers["Sec-Purpose"].ToString().Contains("prefetch", StringComparison.Ordinal);

    /// <summary>URLSearchParams.get と同じく、同じ名前が並んだら先頭だけ</summary>
    private static string? First(HttpContext ctx, string name) =>
        ctx.Request.Query.TryGetValue(name, out var v) && v.Count > 0 ? v[0] : null;

    /// <summary>Cookie を消す (SvelteKit の cookies.delete と同じく、付けたときの属性も添える)</summary>
    /// <summary>戻ってきた state が、封をした Cookie の state と同じか (時間の差で中身を当てられないよう定時間で比べる)</summary>
    public static bool SameState(string? returned, string? expected) =>
        !string.IsNullOrEmpty(returned) && !string.IsNullOrEmpty(expected)
        && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(returned), System.Text.Encoding.UTF8.GetBytes(expected));

    public static CookieOptions Deleted(HttpContext ctx, string path) =>
        new() { Path = path, HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = IsHttps(ctx) };

    /// <summary>
    /// SvelteKit の error(status, message)。画面ならエラーの画面、それ以外は {"message": …}
    /// </summary>
    public static IResult Error(int status, string message) => new ErrorResult(status, message);

    private sealed class ErrorResult(int status, string message) : IResult
    {
        public Task ExecuteAsync(HttpContext ctx) => ErrorPage.Write(ctx, status, message);
    }

    /// <summary>
    /// 門と CSRF の断り (SvelteKit の text(…) と同じく text/plain)。json なら、Accept がちょうど application/json のとき {"message": …}
    /// </summary>
    public static Task Text(HttpContext ctx, int status, string message, bool json = false)
    {
        ctx.Response.StatusCode = status;
        if (json && ctx.Request.Headers.Accept.ToString() == "application/json")
        {
            ctx.Response.ContentType = "application/json";
            return ctx.Response.WriteAsync(Core.Json.Stringify(new System.Text.Json.Nodes.JsonObject { ["message"] = message }));
        }
        ctx.Response.ContentType = "text/plain;charset=UTF-8";
        return ctx.Response.WriteAsync(message);
    }

    /// <summary>303 See Other (SvelteKit の redirect(303, …) と同じ)</summary>
    public static IResult Status303(string location) => new SeeOther(location);

    private sealed class SeeOther(string location) : IResult
    {
        public Task ExecuteAsync(HttpContext ctx)
        {
            ctx.Response.StatusCode = 303;
            ctx.Response.Headers.Location = location;
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// 要求の URL の origin。Gateway は Host をそのまま渡し、プロトコルはいつも https
    /// (Bun 版の adapter-bun と同じ。手元の http://localhost でもログインの戻り先は https になる)
    /// </summary>
    public static string Origin(HttpContext ctx) => $"https://{ctx.Request.Host}";

    /// <summary>Cookie は Secure (プロトコルはいつも https とみなす)</summary>
    public static bool IsHttps(HttpContext ctx) => true;
}
