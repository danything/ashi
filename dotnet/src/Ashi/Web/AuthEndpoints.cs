using Ashi.Core;

namespace Ashi.Web;

/// <summary>ログインの入口・Entra からの戻り・ログアウト (routes/auth・logout)</summary>
public static class AuthEndpoints
{
    public static void Map(WebApplication app, Auth auth)
    {
        app.MapGet("/auth/login", (HttpContext ctx) =>
        {
            if (!auth.Configured()) return Results.Text("Entra ID のログインが設定されていません", statusCode: 503);
            var (url, pending) = auth.StartLogin($"{Origin(ctx)}/auth/callback", Auth.SafeTo(ctx.Request.Query["to"]));
            ctx.Response.Cookies.Append(Auth.LoginCookie, auth.Seal(auth.PendingNode(pending)), new CookieOptions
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
            var pending = Auth.PendingOf(auth.Unseal(ctx.Request.Cookies[Auth.LoginCookie]));
            ctx.Response.Cookies.Delete(Auth.LoginCookie, new CookieOptions { Path = "/auth" });
            var q = ctx.Request.Query;
            if (!string.IsNullOrEmpty(q["error"]))
                return Results.Text($"認可が中断されました: {(string.IsNullOrEmpty(q["error_description"]) ? q["error"] : q["error_description"])}", statusCode: 400);
            var code = q["code"].ToString();
            if (code == "") return Results.Text("認可コードがありません", statusCode: 400);
            if (pending is null || q["state"] != pending.State)
                return Results.Text("state が一致しません。もう一度ログインしてください", statusCode: 400);
            SessionUser user;
            try
            {
                user = await auth.FinishLogin(code, $"{Origin(ctx)}/auth/callback", pending, Time.Now(), ctx.RequestAborted);
            }
            catch (AuthException e)
            {
                return Results.Text(e.Message, statusCode: 403);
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
            ctx.Response.Cookies.Delete(Auth.SessionCookie, new CookieOptions { Path = "/" });
            return Status303("/login");
        });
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
    /// 要求の URL の origin。Gateway は Host をそのまま渡す。プロトコルは X-Forwarded-Proto があれば従い、
    /// 無ければ https (Bun 版の adapter-bun の既定と同じ)。手元 (localhost・10.x) だけ要求のまま
    /// </summary>
    public static string Origin(HttpContext ctx) => $"{Proto(ctx)}://{ctx.Request.Host}";

    public static bool IsHttps(HttpContext ctx) => Proto(ctx) == "https";

    private static string Proto(HttpContext ctx)
    {
        if (ctx.Request.Headers["X-Forwarded-Proto"].ToString() is { Length: > 0 } fp) return fp.Split(',')[0].Trim();
        var host = ctx.Request.Host.Host;
        return host is "localhost" or "127.0.0.1" or "[::1]" || host.StartsWith("10.", StringComparison.Ordinal) ? ctx.Request.Scheme : "https";
    }
}
