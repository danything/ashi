using System.Net;
using System.Text.Json.Nodes;
using Ashi.Heads;

namespace Ashi.Tests;

/// <summary>Messages API を叩く下回り (送るヘッダーと、流れの途切れの時間切れ)</summary>
[TestClass]
public sealed class ClaudeClientTests
{
    public TestContext TestContext { get; set; } = null!;

    private static readonly Func<string, string?> Env = k => k == "ANTHROPIC_API_KEY" ? "sk-ant-api-test" : null;

    [TestMethod(DisplayName = "鍵は Authorization: Bearer で、版は anthropic-version で送る")]
    public async Task SendsBearerAndVersion()
    {
        var api = new FakeClaudeApi(FakeClaudeApi.Stream("claude-opus-5-5", "end_turn", FakeClaudeApi.Text("{}")));
        var client = new ClaudeClient(api.Client(), Env);
        await client.Stream(new JsonObject { ["model"] = "claude-opus-5-5" }, ["b1"], TestContext.CancellationToken);
        var req = api.Requests.Single().Request;
        var auth = req.Headers.Authorization;
        Assert.IsNotNull(auth);
        Assert.AreEqual("Bearer", auth.Scheme);
        Assert.AreEqual("sk-ant-api-test", auth.Parameter);
        Assert.AreEqual(ClaudeClient.ApiVersion, req.Headers.GetValues("anthropic-version").Single());
        Assert.AreEqual("b1", req.Headers.GetValues("anthropic-beta").Single());
        Assert.IsFalse(req.Headers.Contains("x-api-key"));
    }

    /// <summary>ヘッダーは返すが、本文は何も流さないまま止まる</summary>
    private sealed class Silent : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Hang()) });
        }
    }

    private sealed class Hang : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [TestMethod(DisplayName = "流れの本文が何も届かないまま上限を過ぎたら切る (やり直しの回数まで試してから投げる)")]
    public async Task IdleStreamTimesOut()
    {
        var handler = new Silent();
        var client = new ClaudeClient(new HttpClient(handler), Env, (_, _) => Task.CompletedTask) { IdleTimeout = TimeSpan.FromMilliseconds(100) };
        var e = await Assert.ThrowsAsync<IOException>(() =>
            client.Stream(new JsonObject { ["model"] = "claude-opus-5-5" }, [], TestContext.CancellationToken));
        Assert.Contains("途切れた", e.Message);
        Assert.AreEqual(ClaudeClient.MaxRetries + 1, handler.Calls);
    }
}
