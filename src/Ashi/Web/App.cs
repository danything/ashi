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
        // TZ の表が無ければ、画面でも CLI でも日の区切りがずれるので、どちらでも先に確かめる
        Time.EnsureZone(Environment.GetEnvironmentVariable);
        if (args.Length > 0) return await Cli.Run(args);
        var app = Build(args);
        await app.RunAsync();
        return 0;
    }

    [GeneratedRegex(@"^/(login|auth/(login|callback)|health|healthz)\z")]
    private static partial Regex PublicPath();

    /// <summary>フォームが送れる形 (SvelteKit の is_form_content_type と同じ。中身の形が無いものも含む)</summary>
    private static bool FormLike(string? contentType)
    {
        var t = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        return t is "" or "application/x-www-form-urlencoded" or "multipart/form-data" or "text/plain" or "application/x-sveltekit-formdata";
    }

    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        var port = Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } p ? p : "3000";
        var host = Environment.GetEnvironmentVariable("HOST") is { Length: > 0 } h ? h : "0.0.0.0";
        builder.WebHost.UseUrls($"http://{(host.Contains(':') ? $"[{host}]" : host)}:{port}");
        // 止めるとき、流れている要求を待つ上限 (Bun 版の SHUTDOWN_TIMEOUT=10 と同じ。Pod の猶予 30 秒の中で歩みの片付けも済むように)
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(10));
        // 受け取る本文の上限 (Bun 版と同じ BODY_SIZE_LIMIT。/owner の材料・X のアーカイブ)
        BodySize.Apply(builder, BodySize.Parse(Environment.GetEnvironmentVariable("BODY_SIZE_LIMIT")));
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
        // 要求ごとの行 (Hosting・Routing の info) は出さない。Bun 版も出さず、/auth/callback の code が URL ごと残る
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Services.AddHttpClient();
        builder.Services.AddSingleton(sp => new Auth(Environment.GetEnvironmentVariable, () => sp.GetRequiredService<IHttpClientFactory>().CreateClient("auth")));
        builder.Services.AddSingleton(_ => new Store(Path.GetFullPath(Environment.GetEnvironmentVariable("ASHI_HOME") is { Length: > 0 } home ? home : "data")));
        builder.Services.AddSingleton(sp => new Runtime(sp.GetRequiredService<Store>()));
        // 既定の HtmlEncoder は ASCII の外を全部 &#x..; にする。日本語はそのまま出す (< > & " は変わらず逃がす)
        builder.Services.AddSingleton(System.Text.Encodings.Web.HtmlEncoder.Create(System.Text.Unicode.UnicodeRanges.All));

        builder.Services.AddResponseCompression(o => o.EnableForHttps = true);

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
        // 歩みも同じプロセスで回す (ASHI_WALK=0 なら画面だけ。ASHI_SEED があれば決まった列のさいころ)。
        // 終わるときは歩みと頭の CLI を止める (残るとプロセスが終わらず、Pod が殺されるまで待つ)
        var runtime = app.Services.GetRequiredService<Runtime>();
        app.Lifetime.ApplicationStarted.Register(runtime.StartWalking);
        app.Lifetime.ApplicationStopping.Register(runtime.Shutdown);
        var auth = app.Services.GetRequiredService<Auth>();
        if (!auth.Configured()) Console.Error.WriteLine("ENTRA_* か SESSION_SECRET が空です。誰もログインできません");

        // 家の中と VPN からは Cloudflare を通らないので、ここで圧縮する。よそのサイトから始まった要求には圧縮しない (BREACH)
        app.UseWhen(ctx => ctx.Request.Headers["Sec-Fetch-Site"].ToString() is not ("cross-site" or "same-site"), b => b.UseResponseCompression());
        // 画面のファイル (CSS・JS・アイコン) は門の前で配る (ログインの画面にも要る)
        app.UseAssets();

        // よそのサイトからのフォームの送信は断る (SvelteKit の CSRF の確かめと同じ。ログインの門より先)。
        // POST・PUT・PATCH・DELETE で、フォームが送れる形なら、Origin が https://<Host> と一致するときだけ通す
        app.Use(async (ctx, next) =>
        {
            var req = ctx.Request;
            if ((HttpMethods.IsPost(req.Method) || HttpMethods.IsPut(req.Method) || HttpMethods.IsPatch(req.Method) || HttpMethods.IsDelete(req.Method))
                && FormLike(req.ContentType)
                && req.Headers.Origin.ToString() != AuthEndpoints.Origin(ctx))
            {
                await AuthEndpoints.Text(ctx, 403, $"Cross-site {req.Method} form submissions are forbidden", json: true);
                return;
            }
            await next();
        });

        // ログイン無しで開けるのは、ログインの画面と Entra からの戻り、health だけ。画面を開いた人は、そのまま Entra へ送る
        // (/login の画面で止めるのは、ログアウトの後と、Entra が未設定のとき)
        app.Use(async (ctx, next) =>
        {
            var user = auth.ResolveSession(ctx.Request.Cookies[Auth.SessionCookie], Time.Now());
            ctx.Items["user"] = user;
            // 画面の入れ替え (htmx) では済まないとき (開いたままの画面の JS が古い・ログインが切れた) は、ブラウザで開き直させる
            if (ctx.Request.Headers["HX-Request"] == "true" && (user is null || (ctx.Request.Method == "GET" && ctx.Request.Headers["HX-Version"] != Assets.Version)))
            {
                ctx.Response.Headers.CacheControl = "no-store";
                if (ctx.Request.Method == "GET")
                    ctx.Response.Headers["HX-Redirect"] = AuthEndpoints.Origin(ctx) + ctx.Request.Path.ToUriComponent() + ctx.Request.QueryString.ToUriComponent();
                else ctx.Response.Headers["HX-Refresh"] = "true";
                return;
            }
            if (!PublicPath().IsMatch(ctx.Request.Path.Value ?? "") && user is null)
            {
                var wantsHtml = ctx.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.Ordinal);
                if (ctx.Request.Method != "GET" || !wantsHtml)
                {
                    await AuthEndpoints.Text(ctx, 401, "login required");
                    return;
                }
                // 戻るときに古い控えを使わせない (ログインし直した後に、もう一度 Entra へ送られる)
                ctx.Response.Headers.CacheControl = "no-store";
                ctx.Response.Redirect($"{(auth.Configured() ? "/auth/login" : "/login")}?to={Uri.EscapeDataString(ctx.Request.Path + ctx.Request.QueryString)}");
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
