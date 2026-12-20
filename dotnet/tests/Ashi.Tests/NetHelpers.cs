using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>偽の応答 (Bun の new Response(...) と Response.json(...))</summary>
internal static class Res
{
    public static HttpResponseMessage Text(string body, string type = "text/plain;charset=UTF-8", int status = 200)
    {
        var res = new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
        res.Content.Headers.TryAddWithoutValidation("content-type", type);
        return res;
    }

    public static HttpResponseMessage Bytes(byte[] body, string type, int status = 200)
    {
        var res = new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent(body) };
        res.Content.Headers.TryAddWithoutValidation("content-type", type);
        return res;
    }

    public static HttpResponseMessage Json(JsonNode? v, int status = 200) =>
        Text(Ashi.Core.Json.Stringify(v), "application/json", status);

    public static HttpResponseMessage Redirect(string location, int status = 302)
    {
        var res = new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent([]) };
        res.Headers.TryAddWithoutValidation("location", location);
        return res;
    }
}

/// <summary>決めた答えを返す偽の fetch。受け取った頼みを全部取っておく</summary>
internal sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];
    public List<string> Hits => Requests.Select(r => r.RequestUri!.AbsoluteUri).ToList();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(reply(request));
    }
}

internal static class Net
{
    public static Task<IReadOnlyList<string>> PublicResolve(string _) => Task.FromResult<IReadOnlyList<string>>(["93.184.216.34"]);

    /// <summary>URL の頭ごとに決めた答え。無ければ 404 (text/plain)</summary>
    public static (FakeHandler Handler, GetDeps Deps) Prefix(params (string Prefix, Func<HttpResponseMessage> Res)[] routes)
    {
        var h = new FakeHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            foreach (var (p, r) in routes)
                if (url.StartsWith(p, StringComparison.Ordinal)) return r();
            return Res.Text("nf", status: 404);
        });
        return (h, new GetDeps { Handler = h, Resolve = PublicResolve });
    }

    /// <summary>URL ちょうどに決めた答え。無ければ 404 (text/plain)</summary>
    public static (FakeHandler Handler, GetDeps Deps) Exact(params (string Url, Func<HttpResponseMessage> Res)[] routes)
    {
        var h = new FakeHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            foreach (var (u, r) in routes)
                if (url == u) return r();
            return Res.Text("nf", status: 404);
        });
        return (h, new GetDeps { Handler = h, Resolve = PublicResolve });
    }

    public static Config Cfg(int maxBytes, int timeoutMs = 1000) => new() { Fetch = new() { MaxBytes = maxBytes, TimeoutMs = timeoutMs } };

    /// <summary>道具の入力 ({ url: ... } など)</summary>
    public static JsonElement In(JsonObject o) => JsonDocument.Parse(o.ToJsonString()).RootElement.Clone();

    public static Task<string> Call(this Tool t, JsonObject input) => t.Run(In(input), CancellationToken.None);
}
