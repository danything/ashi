using System.Net;

namespace Ashi.Web;

/// <summary>
/// エンドポイントで起きた error(status, message) の返し方 (SvelteKit と同じく、画面なら素のエラーの画面、
/// それ以外は {"message": …})
/// </summary>
public static class ErrorPage
{
    public static Task Write(HttpContext ctx, int status, string message)
    {
        ctx.Response.StatusCode = status;
        if (!ctx.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.Ordinal))
        {
            ctx.Response.ContentType = "application/json";
            return ctx.Response.WriteAsync(Core.Json.Stringify(new System.Text.Json.Nodes.JsonObject { ["message"] = message }));
        }
        var m = WebUtility.HtmlEncode(message);
        ctx.Response.ContentType = "text/html;charset=UTF-8";
        return ctx.Response.WriteAsync(
            $"<!doctype html><html lang=\"ja\"><head><meta charset=\"utf-8\"><title>{m}</title></head>" +
            $"<body><main><p>{status}</p><h1>{m}</h1></main></body></html>");
    }
}
