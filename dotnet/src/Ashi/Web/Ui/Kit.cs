using System.Text.Json;
using System.Text.Json.Nodes;
using Ashi.Core;
using Microsoft.AspNetCore.Diagnostics;
using RazorSlices;

namespace Ashi.Web.Ui;

/// <summary>画面の道の途中で投げると、その状態のエラー画面になる (SvelteKit の error(status, message))</summary>
public sealed class HttpError(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>フォームアクションの結果 (SvelteKit の <c>return {...}</c> と <c>fail(status, {...})</c>)</summary>
public sealed record ActionResult(int Status, JsonObject Data)
{
    public static ActionResult Ok(JsonObject? data = null) => new(200, data ?? []);

    public static ActionResult Fail(int status, JsonObject data) => new(status, data);
}

/// <summary>フォームアクション。form は送られた中身</summary>
public delegate Task<ActionResult> PageAction(HttpContext http, IFormCollection form);

/// <summary>画面を描く。form はフォームアクションの結果 (無ければ null)</summary>
public delegate Task<IResult> PageRender(HttpContext http, JsonObject? form);

/// <summary>
/// 画面の道 (+page.server.ts の load と actions) を張る。
///
/// SvelteKit の use:enhance は真似ず、素のフォーム送信にする:
/// アクションがうまくいったら結果を Cookie (ashi_form、1 分) に預けて元の画面へ 303 (再読み込みで送り直さない)。
/// fail(4xx) のときは、その状態で結果を添えて画面をそのまま描く (SvelteKit を JS 無しで使ったときと同じ)
/// </summary>
public static class Kit
{
    public const string FormCookie = "ashi_form";

    public static void MapPage(this WebApplication app, string path, PageRender render, IReadOnlyDictionary<string, PageAction>? actions = null, string? after = null, PageRender? failRender = null)
    {
        app.MapGet(path, (Delegate)((HttpContext http) => render(http, TakeFlash(http))));
        app.MapPost(path, async (HttpContext http) =>
        {
            if (actions is null)
            {
                http.Response.Headers.Allow = "GET";
                throw new HttpError(405, "Method Not Allowed");
            }
            if (!actions.TryGetValue(ActionName(http.Request), out var action)) throw new HttpError(404, "Not Found");
            var form = http.Request.HasFormContentType ? await ReadForm(http.Request) : FormCollection.Empty;
            var result = await action(http, form);
            if (result.Status is >= 200 and < 300)
            {
                var to = after ?? http.Request.Path.Value ?? "/";
                // 封をする鍵 (SESSION_SECRET) が無いときは、Bun 版の use:enhance と同じく結果をその場で見せる
                if (result.Data.Count > 0 && !http.Service<Auth>().CanSeal())
                    return await (failRender ?? render)(http, result.Data);
                if (result.Data.Count > 0) PutFlash(http, to, result.Data);
                return AuthEndpoints.Status303(to + (after is null ? QueryWithoutAction(http.Request) : ""));
            }
            var page = await (failRender ?? render)(http, result.Data);
            if (page is RazorSlice slice) slice.StatusCode = result.Status;
            return page;
        });
    }

    /// <summary>フォームを読む。値・ファイルの上限 (FormOptions) を超えたときの InvalidDataException だけを 413 にする (Bun 版も 413)</summary>
    private static async Task<IFormCollection> ReadForm(HttpRequest req)
    {
        try { return await req.ReadFormAsync(); }
        catch (InvalidDataException) { throw new HttpError(413, "Payload Too Large"); }
    }

    /// <summary>GET だけの道で、ほかの画面へ送る (SvelteKit の load の redirect(303, …))。アクションの結果は to へ預ける</summary>
    public static void MapRedirectPage(this WebApplication app, string path, string to, IReadOnlyDictionary<string, PageAction>? actions = null, PageRender? failRender = null) =>
        app.MapPage(path, (_, _) => Task.FromResult(AuthEndpoints.Status303(to)), actions, to, failRender);

    /// <summary>フォームアクションの名前 (?/name)。無ければ default</summary>
    public static string ActionName(HttpRequest req)
    {
        foreach (var key in req.Query.Keys)
            if (key.StartsWith('/')) return key[1..];
        return "default";
    }

    private static string QueryWithoutAction(HttpRequest req)
    {
        var rest = req.Query.Where(q => !q.Key.StartsWith('/'))
            .SelectMany(q => q.Value.Select(v => (q.Key, v ?? "")))
            .ToList();
        return rest.Count == 0 ? "" : "?" + Auth.FormEncode(rest);
    }

    /// <summary>ブラウザが黙って捨てない Cookie の値の長さ (名前と属性を足して 4096 バイトに収める)</summary>
    public const int FlashMax = 3800;

    private static void PutFlash(HttpContext http, string path, JsonObject data)
    {
        http.Response.Cookies.Append(FormCookie, SealFlash(http.Service<Auth>(), path, data), new CookieOptions
        {
            Path = "/",
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = true,
            MaxAge = TimeSpan.FromMinutes(1),
        });
    }

    /// <summary>
    /// 結果を封をした値にする。長すぎたら、いちばん長い文を半分に切る (末尾に …) のを収まるまで繰り返す
    /// (数や真偽はそのまま残るので、結果の要点は出る)。切っても縮まない短い文は空にし、
    /// FlashCuts 回で収まらなければ中身を空にする。切ったらログに残す
    /// </summary>
    public static string SealFlash(Auth auth, string path, JsonObject data)
    {
        var copy = (JsonObject)data.DeepClone();
        string Seal() => auth.Seal(new JsonObject { ["path"] = path, ["data"] = copy.DeepClone() });
        var value = Seal();
        if (value.Length <= FlashMax) return value;
        for (var i = 0; value.Length > FlashMax; i++)
        {
            var longest = Strings(copy).MaxBy(v => v.GetValue<string>().Length);
            var text = longest?.GetValue<string>() ?? "";
            if (i >= FlashCuts || text.Length == 0)
            {
                copy = [];
                value = Seal();
                break;
            }
            JsonNode cut = JsonValue.Create(Halve(text));
            // ReplaceWith<T> は AOT で使えないので、親から差し替える
            if (longest!.Parent is JsonArray arr) arr[longest.GetElementIndex()] = cut;
            else longest.Parent![longest.GetPropertyName()] = cut;
            value = Seal();
        }
        Console.Error.WriteLine($"[ashi] {path} の結果が Cookie に収まらないので切った (封をして {auth.Seal(data.DeepClone()).Length} 字)");
        return value;
    }

    /// <summary>切る回数の上限 (短い文がたくさん並んでいても止まるように)</summary>
    public const int FlashCuts = 64;

    /// <summary>文を半分にして … を付ける。2 字以下は切っても縮まないので空にする。サロゲートペアは割らない</summary>
    public static string Halve(string text)
    {
        if (text.Length <= 2) return "";
        var n = text.Length / 2;
        if (char.IsHighSurrogate(text[n - 1])) n--;
        return text[..n] + "…";
    }

    private static List<JsonValue> Strings(JsonNode? node) => node switch
    {
        JsonValue v when v.GetValueKind() == JsonValueKind.String => [v],
        JsonObject o => [.. o.SelectMany(p => Strings(p.Value))],
        JsonArray a => [.. a.SelectMany(Strings)],
        _ => [],
    };

    /// <summary>預けたアクションの結果を受け取る (この道に宛てたものだけ。受け取ったら消す)</summary>
    private static JsonObject? TakeFlash(HttpContext http)
    {
        var raw = http.Request.Cookies[FormCookie];
        if (raw is null) return null;
        var sealedValue = http.Service<Auth>().Unseal(raw);
        if (sealedValue.Str("path") != http.Request.Path.Value) return null;
        http.Response.Cookies.Delete(FormCookie, new CookieOptions { Path = "/" });
        return sealedValue?["data"] as JsonObject;
    }

    /// <summary>フォームの値 (String(form.get(name) ?? ""))</summary>
    public static string Field(IFormCollection form, string name) =>
        form.TryGetValue(name, out var v) && v.Count > 0 ? v[0] ?? "" : "";

    /// <summary>ログインしている人 (hooks の locals.user)</summary>
    public static SessionUser? User(this HttpContext http) => http.Items["user"] as SessionUser;

    /// <summary>locals.user?.name ?? "?"</summary>
    public static string UserName(this HttpContext http) => http.User()?.Name ?? "?";

    public static T Service<T>(this HttpContext http) where T : notnull => http.RequestServices.GetRequiredService<T>();

    /// <summary>
    /// 画面の道で投げたエラーを、SvelteKit の既定のエラー画面 (枠 + 状態 + 文) にする。
    /// HTML を求めていない要求には {"message"} の JSON (SvelteKit と同じ)。
    /// 投げたものは ASP.NET Core の例外ハンドラーで、道の無い・メソッドの違う空の 4xx は StatusCodePages で受ける
    /// </summary>
    public static void UseErrorPages(this WebApplication app)
    {
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            // HttpError(404) も画面で返す (既定は 404 を返すハンドラーのとき元の例外を投げ直す)
            AllowStatusCode404Response = true,
            // 画面の道が投げる HttpError は想定どおりの返事なので、エラーとして記録しない
            // 本文が上限 (BODY_SIZE_LIMIT) を超えたのも、送り手の誤りなので記録しない
            SuppressDiagnosticsCallback = c => c.Exception is HttpError or BadHttpRequestException,
            ExceptionHandler = http => http.Features.Get<IExceptionHandlerFeature>()?.Error switch
            {
                HttpError e => WriteError(http, e.Status, e.Message),
                // Kestrel の本文の上限 (413) など。Bun 版も 413 Payload Too Large
                BadHttpRequestException e => WriteError(http, e.StatusCode, e.StatusCode == 413 ? "Payload Too Large" : ReasonPhrase(e.StatusCode)),
                _ => WriteError(http, 500, "Internal Error"),
            },
        });
        app.UseStatusCodePages(c => WriteError(c.HttpContext, c.HttpContext.Response.StatusCode, ReasonPhrase(c.HttpContext.Response.StatusCode)));
    }

    private static string ReasonPhrase(int status) => Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status);

    public static Task WriteError(HttpContext http, int status, string message)
    {
        http.Response.Clear();
        http.Response.StatusCode = status;
        if (!http.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.Ordinal))
            return JsonText(new JsonObject { ["message"] = message }, status).ExecuteAsync(http);
        var slice = Slices.Pages.Error.Create(new ErrorModel(Chrome.For(http), status, message));
        slice.StatusCode = status;
        return ((IResult)slice).ExecuteAsync(http);
    }

    /// <summary>JSON をそのまま (JSON.stringify と同じく日本語は字のまま)</summary>
    public static IResult JsonText(JsonNode node, int status = 200) =>
        Results.Text(Json.Stringify(node), "application/json", System.Text.Encoding.UTF8, status);

    public static string Str(this JsonObject? o, string key) =>
        o?[key] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : "";

    public static bool Has(this JsonObject? o, string key) => o is not null && o.ContainsKey(key);
}
