using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Heads;

namespace Ashi.Tests;

[TestClass]
public sealed class McpTests
{
    private static JsonObject Rpc(string json) => Json.Obj(json);

    private static readonly System.Text.Json.JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // tests/papers.test.ts の「MCP サーバー」。本物の道具 (tools 組) を使う
    [TestMethod(DisplayName = "道具の一覧を返し、知らない道具は断る。通知には返事をしない")]
    [Ignore("tools 待ち")]
    public async Task ListAndRefuse()
    {
        var list = await Mcp.Handle(Rpc("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""));
        var names = (list?["result"]?["tools"]?.AsArray() ?? []).Select(t => t?["name"]?.GetValue<string>()).ToList();
        Assert.AreSequenceEqual(new[] { "fetch_url", "find_papers", "read_paper", "archived_copy" }, names);
        var init = await Mcp.Handle(Rpc("""{"jsonrpc":"2.0","id":2,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}"""));
        Assert.AreEqual("2025-06-18", init!["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.AreEqual("{}", init!["result"]!["capabilities"]!["tools"]!.ToJsonString(Relaxed));
        Assert.IsNull(await Mcp.Handle(Rpc("""{"jsonrpc":"2.0","method":"notifications/initialized"}""")));
        var bad = await Mcp.Handle(Rpc("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"write_file"}}"""));
        Assert.IsNotNull(bad!["error"]);
        // 手元のネットワークは MCP の fetch_url でも読まない
        var priv = await Mcp.Handle(Rpc("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"fetch_url","arguments":{"url":"http://127.0.0.1/"}}}"""));
        Assert.IsTrue(priv!["result"]!["isError"]!.GetValue<bool>());
    }

    // --- C# で足したもの (偽の道具で、やり取りの形だけを見る) ---

    private static readonly Tool[] Fake =
    [
        new Tool
        {
            Name = "echo",
            Description = "そのまま返す",
            InputSchema = Json.Obj("""{"type":"object"}"""),
            Run = (input, _) => Task.FromResult(input.GetRawText()),
        },
        new Tool
        {
            Name = "boom",
            Description = "失敗する",
            InputSchema = [],
            Run = (_, _) => throw new InvalidOperationException("壊れた"),
        },
    ];

    [TestMethod(DisplayName = "initialize・ping・tools/list・tools/call と、知らない道具・知らない呼び名")]
    public async Task Protocol()
    {
        var init = await Mcp.Handle(Rpc("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}"""), Fake);
        Assert.AreEqual("""{"id":1,"result":{"protocolVersion":"2025-06-18","capabilities":{"tools":{}},"serverInfo":{"name":"ashi","version":"1"}}}""", init!.ToJsonString(Relaxed));
        Assert.AreEqual("""{"id":"p","result":{}}""", (await Mcp.Handle(Rpc("""{"id":"p","method":"ping"}"""), Fake))!.ToJsonString(Relaxed));
        var list = await Mcp.Handle(Rpc("""{"id":2,"method":"tools/list"}"""), Fake);
        Assert.AreEqual("""{"name":"echo","description":"そのまま返す","inputSchema":{"type":"object"}}""", list!["result"]!["tools"]![0]!.ToJsonString(Relaxed));
        var call = await Mcp.Handle(Rpc("""{"id":3,"method":"tools/call","params":{"name":"echo","arguments":{"a":1}}}"""), Fake);
        Assert.AreEqual("""{"id":3,"result":{"content":[{"type":"text","text":"{\"a\":1}"}]}}""", call!.ToJsonString(Relaxed));
        var boom = await Mcp.Handle(Rpc("""{"id":4,"method":"tools/call","params":{"name":"boom"}}"""), Fake);
        Assert.AreEqual("""{"id":4,"result":{"content":[{"type":"text","text":"壊れた"}],"isError":true}}""", boom!.ToJsonString(Relaxed));
        var none = await Mcp.Handle(Rpc("""{"id":5,"method":"tools/call","params":{"name":"write_file"}}"""), Fake);
        Assert.AreEqual(-32602, none!["error"]!["code"]!.GetValue<int>());
        Assert.AreEqual("write_file という道具は無い", none!["error"]!["message"]!.GetValue<string>());
        var unknown = await Mcp.Handle(Rpc("""{"id":6,"method":"resources/list"}"""), Fake);
        Assert.AreEqual(-32601, unknown!["error"]!["code"]!.GetValue<int>());
        Assert.IsNull(await Mcp.Handle(Rpc("""{"id":null,"method":"ping"}"""), Fake));
    }

    [TestMethod(DisplayName = "標準入力の 1 行ずつに答え、壊れた行には -32700、入力が閉じたら抜ける")]
    public async Task Serve()
    {
        var input = new StringReader("""
            {"jsonrpc":"2.0","id":1,"method":"ping"}

            not json
            {"jsonrpc":"2.0","method":"notifications/initialized"}
            {"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"echo","arguments":{}}}
            """);
        var output = new StringWriter();
        Assert.AreEqual(0, await Mcp.Serve(input, output, Fake));
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        Assert.HasCount(3, lines);
        Assert.Contains("""{"jsonrpc":"2.0","id":null,"error":{"code":-32700,"message":"JSON として読めない"}}""", lines);
        Assert.Contains("""{"jsonrpc":"2.0","id":1,"result":{}}""", lines);
        Assert.Contains("""{"jsonrpc":"2.0","id":2,"result":{"content":[{"type":"text","text":"{}"}]}}""", lines);
    }
}

[TestClass]
public sealed class MakeTests
{
    [TestMethod(DisplayName = "設定の head から頭を作り、Claude Code には同じ実行ファイルの mcp を渡す")]
    public void MakeHead()
    {
        var cfg = ConfigRules.Default();
        Assert.IsInstanceOfType<ClaudeHead>(Make.MakeHead(cfg, "/tmp/h"));
        cfg.Head = "claude-code";
        cfg.Model = "claude-sonnet-5-5";
        var head = Make.MakeHead(cfg, "/tmp/h");
        Assert.IsInstanceOfType<ClaudeCodeHead>(head);
        Assert.AreEqual("claude-sonnet-5-5", head.Name);
        var mcp = Make.McpServer("/tmp/h");
        Assert.IsNotNull(mcp);
        Assert.Contains("mcp", mcp.Args);
        Assert.AreEqual($"--home={Path.GetFullPath("/tmp/h")}", mcp.Args[^1]);
    }
}
