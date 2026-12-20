using System.Text.RegularExpressions;
using Ashi.Core;
using Ashi.Web.Ui;

namespace Ashi.Web;

/// <summary>
/// 画面のサーバー。歩みも同じプロセスで回す (状態ファイルを 2 つのプロセスで書き合わないため)。
/// PORT (既定 3000)・HOST (既定 0.0.0.0) で待ち受ける (Bun 版の adapter-bun と同じ名前)
/// </summary>
public static partial class App
{
    public static async Task<int> Start(string[] args)
    {
        if (args.Length > 0) return await Cli.Run(args);
        var app = Build(args);
        await app.RunAsync();
        return 0;
    }

    [GeneratedRegex("^/(login|auth/(login|callback)|health|healthz)$")]
    private static partial Regex PublicPath();

    private static bool FormLike(string? contentType)
    {
        var t = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        return t is "" or "application/x-www-form-urlencoded" or "multipart/form-data" or "text/plain";
    }

    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        var port = Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } p ? p : "3000";
        var host = Environment.GetEnvironmentVariable("HOST") is { Length: > 0 } h ? h : "0.0.0.0";
        builder.WebHost.UseUrls($"http://{(host.Contains(':') ? $"[{host}]" : host)}:{port}");
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
        builder.Services.AddHttpClient();
        builder.Services.AddSingleton(sp => new Auth(Environment.GetEnvironmentVariable, sp.GetRequiredService<IHttpClientFactory>().CreateClient("auth")));
        builder.Services.AddSingleton(_ => new Store(Path.GetFullPath(Environment.GetEnvironmentVariable("ASHI_HOME") is { Length: > 0 } home ? home : "data")));
        builder.Services.AddSingleton<Runtime>();
        // 既定の HtmlEncoder は ASCII の外を全部 &#x..; にする。日本語はそのまま出す (< > & " は変わらず逃がす)
        builder.Services.AddSingleton(System.Text.Encodings.Web.HtmlEncoder.Create(System.Text.Unicode.UnicodeRanges.All));

        var app = builder.Build();
        var store = app.Services.GetRequiredService<Store>();
        if (!store.Exists()) store.Init();
        // 前の版の設定 (環境変数・settings.json) を一度だけ ashi.json に取り込む。以後は画面の「設定」だけ
        switch (store.ImportLegacyConfig())
        {
            case ("imported", var from):
                Console.WriteLine($"[ashi] 設定を ashi.json に取り込んだ: {string.Join('・', from)}");
                break;
            case ("ignored", var from):
                Console.Error.WriteLine($"[ashi] {string.Join('・', from)} は取り込み済みで、もう読んでいない。設定は画面の「設定」で変える。環境変数は消してよい");
                break;
        }
        var auth = app.Services.GetRequiredService<Auth>();
        if (!auth.Configured()) Console.Error.WriteLine("ENTRA_* か SESSION_SECRET が空です。誰もログインできません");

        // 画面のファイル (CSS・JS・アイコン) は門の前で配る (ログインの画面にも要る)
        app.UseAssets();

        // よそのサイトからのフォームの送信は断る (SvelteKit の CSRF の確かめと同じ。ログインの門より先)。
        // GET・HEAD 以外で、フォームが送れる形 (中身の形が無い・urlencoded・multipart・text/plain) なら、
        // Origin が https://<Host> と一致するときだけ通す
        app.Use(async (ctx, next) =>
        {
            var req = ctx.Request;
            if (!HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method) && FormLike(req.ContentType)
                && req.Headers.Origin.ToString() != AuthEndpoints.Origin(ctx))
            {
                ctx.Response.StatusCode = 403;
                await ctx.Response.WriteAsync("Cross-site POST form submissions are forbidden");
                return;
            }
            await next();
        });

        // ログイン無しで開けるのは、ログインの画面と Entra からの戻り、health だけ
        app.Use(async (ctx, next) =>
        {
            var user = auth.ResolveSession(ctx.Request.Cookies[Auth.SessionCookie], Time.Now());
            ctx.Items["user"] = user;
            if (!PublicPath().IsMatch(ctx.Request.Path.Value ?? "") && user is null)
            {
                var wantsHtml = ctx.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.Ordinal);
                if (ctx.Request.Method != "GET" || !wantsHtml)
                {
                    ctx.Response.StatusCode = 401;
                    await ctx.Response.WriteAsync("login required");
                    return;
                }
                ctx.Response.Redirect($"/login?to={Uri.EscapeDataString(ctx.Request.Path + ctx.Request.QueryString)}");
                return;
            }
            // 中身は持ち主の頭の中なので、どこにもキャッシュさせない
            ctx.Response.OnStarting(() =>
            {
                ctx.Response.Headers.CacheControl = "private, no-store";
                return Task.CompletedTask;
            });
            await next();
        });

        // 画面の道で投げたエラーは SvelteKit の既定のエラー画面にする
        app.UseErrorPages();

        app.MapGet("/health", () => Results.Text("ok"));
        app.MapGet("/healthz", () => Results.Text("ok"));
        AuthEndpoints.Map(app, auth);
        app.MapPages();
        return app;
    }
}
