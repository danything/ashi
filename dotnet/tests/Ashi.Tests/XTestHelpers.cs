using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Tests;

/// <summary>X の偽物 (tests/x.test.ts の fakeX)。受けた要求を取っておく</summary>
internal sealed class FakeX(Func<FakeX.Request, HttpResponseMessage> handler) : HttpMessageHandler
{
    public sealed record Request(string Url, string Method, string? Body, string? Authorization);

    public List<Request> Calls { get; } = [];

    public HttpClient Client => new(this, disposeHandler: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var auth = request.Headers.TryGetValues("authorization", out var v) ? string.Join(",", v) : null;
        var r = new Request(request.RequestUri!.ToString(), request.Method.Method, body, auth);
        Calls.Add(r);
        return handler(r);
    }

    /// <summary>Response.json(v)</summary>
    public static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    /// <summary>new Response(text, { status })</summary>
    public static HttpResponseMessage Text(string text, int status) => new((HttpStatusCode)status)
    {
        Content = new StringContent(text),
    };
}

internal static class XTest
{
    public static readonly Func<string, string?> Env = k => k switch
    {
        "X_CLIENT_ID" => "cid",
        "X_CLIENT_SECRET" => "sec",
        _ => null,
    };

    /// <summary>new Date("…") (オフセットが無ければローカル時刻)</summary>
    public static DateTimeOffset Date(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>JSON の深い比べ (toEqual)</summary>
    public static void JsonEqual(string expected, string? actual) =>
        Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(expected), actual is null ? null : JsonNode.Parse(actual)),
            $"expected {expected} but got {actual}");

    /// <summary>x.test.ts の connect: アカウントをつなぎ、X を有効にする</summary>
    public static void Connect(Store store, DateTimeOffset now, Func<XAccount, XAccount>? over = null)
    {
        var a = new XAccount
        {
            UserId = "ashi-id",
            Username = "DoaRetail",
            AccessToken = "at",
            RefreshToken = "rt",
            ExpiresAt = Time.Iso(now.AddMilliseconds(3600_000)),
            ConnectedAt = Time.Iso(now),
        };
        store.SaveXAccount(over is null ? a : over(a));
        store.WriteText("ashi.json", """
            {"x":{"enabled":true,"dailyUsd":1,"maxPostsPerDay":2,"maxRepliesPerDay":2,"mentionsEveryMinutes":60}}
            """);
    }
}

/// <summary>決まった塊ごとに返す流れ (ReadableStream の enqueue)</summary>
internal sealed class ChunkedStream(params string[] chunks) : Stream
{
    private int _i;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_i >= chunks.Length) return 0;
        var b = Encoding.UTF8.GetBytes(chunks[_i++]);
        b.CopyTo(buffer, offset);
        return b.Length;
    }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal static class XTestExt
{
    /// <summary>つながっているはずのアカウント (無ければ落とす)</summary>
    public static XAccount Acct(Store store)
    {
        var a = store.XAccount();
        Assert.IsNotNull(a);
        return a;
    }
}
