using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Heads;

namespace Ashi.Tests;

/// <summary>
/// tests/claude-code.test.ts。本物の claude の代わりに sh の偽物を動かす
/// (TS 版は bun で書いていたが、テストの入れ物に bun が無いので sh で。受け取った引数・標準入力・環境は
/// structured_output ではなくファイルに書き出して、そこを見る)。walk を通す「1 日の歩数の上限」の 3 本は取りまとめ役が後で
/// </summary>
[TestClass]
[OSCondition(OperatingSystems.Linux | OperatingSystems.OSX)]
public sealed class ClaudeCodeTests
{
    private static string _root = "";
    private static string _rec = "";
    private static readonly Dictionary<string, string> Bin = [];

    /// <summary>
    /// 偽の claude は全部ここで先に書いておく。書いた直後に実行すると、ほかの子プロセスの起動と
    /// 重なったときに Linux が ETXTBSY (text file busy) で実行を拒むことがある
    /// </summary>
    [ClassInitialize]
    public static void Init(TestContext _)
    {
        _root = Path.Combine(Path.GetTempPath(), "ashi-test", "claude-code-" + Guid.NewGuid().ToString("N")[..10]);
        _rec = Path.Combine(_root, "rec");
        Directory.CreateDirectory(_rec);
        Bin["echo"] = FakeClaude("echo", $$$"""
            d='{{{_rec}}}'
            : > "$d/args"
            for a in "$@"; do printf '%s\n' "$a" >> "$d/args"; done
            cat > "$d/stdin"
            pwd > "$d/cwd"
            printf '%s' "${ANTHROPIC_API_KEY-(unset)}" > "$d/apiKey"
            printf '%s' "${CLAUDE_CODE_OAUTH_TOKEN-(unset)}" > "$d/oauth"
            printf '%s' "${SESSION_SECRET-(unset)}" > "$d/session"
            printf '%s' "${X_CLIENT_SECRET-(unset)}" > "$d/xSecret"
            printf '%s' "${LC_ALL-(unset)}" > "$d/lcAll"
            echo '{"is_error":false,"usage":{"input_tokens":10,"output_tokens":5,"cache_read_input_tokens":100},"structured_output":{"ok":true}}'
            """);
        Bin["unauthorized"] = FakeClaude("unauthorized", """
            echo '{"is_error":true,"api_error_status":401,"result":"Failed to authenticate. API Error: 401 OAuth access token is invalid."}'
            exit 1
            """);
        Bin["notJson"] = FakeClaude("notJson", "echo oops");
        Bin["noShape"] = FakeClaude("noShape", """echo '{"is_error":false,"result":"text"}'""");
        Bin["maxTurns"] = FakeClaude("maxTurns", """echo '{"is_error":true,"subtype":"error_max_turns","num_turns":41,"result":""}'""");
    }

    [ClassCleanup]
    public static void Cleanup()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static string FakeClaude(string name, string body)
    {
        var bin = Path.Combine(_root, name);
        File.WriteAllText(bin, "#!/bin/sh\n" + body.ReplaceLineEndings("\n") + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(bin, (UnixFileMode)0b111_101_101);
        return bin;
    }

    private static string Rec(string name) => File.ReadAllText(Path.Combine(_rec, name));

    private static List<string> Args() => [.. Rec("args").Split('\n')[..^1]];

    private static Dictionary<string, string?> PathOnly() => new() { ["PATH"] = Environment.GetEnvironmentVariable("PATH") };

    private static ThinkRequest Req(string task = "t", IReadOnlyList<Tool>? tools = null, bool allowWeb = false, IReadOnlyList<Turn>? history = null, string prompt = "p") => new()
    {
        Task = task,
        System = "s",
        History = history,
        Prompt = prompt,
        Schema = Json.Obj("{}"),
        Tools = tools,
        AllowWeb = allowWeb,
    };

    public TestContext TestContext { get; set; } = null!;

    private Task<ThinkResult<JsonNode>> Think(IHead head, ThinkRequest req) => head.ThinkJson(req, TestContext.CancellationToken);

    private static Tool X() => new() { Name = "x", Description = "", InputSchema = [], Run = (_, _) => Task.FromResult("") };

    [TestMethod(DisplayName = "プロンプトは標準入力、道具は notes/ の Read と web だけ、API キーと要らない秘密は渡さない")]
    public async Task ArgsAndEnv()
    {
        var home = Path.Combine(_root, "home-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(home);
        var head = new ClaudeCodeHead(new ClaudeCodeHeadOptions
        {
            Home = home,
            Bin = Bin["echo"],
            Env = new Dictionary<string, string?>
            {
                ["PATH"] = Environment.GetEnvironmentVariable("PATH"),
                ["ANTHROPIC_API_KEY"] = "sk-ant-api-x",
                ["CLAUDE_CODE_OAUTH_TOKEN"] = "sk-ant-oat-y",
                ["SESSION_SECRET"] = "s",
                ["X_CLIENT_SECRET"] = "x",
                ["LC_ALL"] = "C.UTF-8",
            },
        });
        var r = await Think(head, Req("explore", [X()], allowWeb: true, history: [new Turn("user", "前の話")], prompt: "問いを歩く"));
        Assert.IsTrue(r.Output["ok"]!.GetValue<bool>());
        Assert.Contains("持ち主: 前の話", Rec("stdin"));
        Assert.Contains("問いを歩く", Rec("stdin"));
        Assert.AreEqual(home, Rec("cwd").Trim());
        Assert.AreEqual("(unset)", Rec("apiKey"));
        Assert.AreEqual("(unset)", Rec("session"));
        Assert.AreEqual("(unset)", Rec("xSecret"));
        Assert.AreEqual("C.UTF-8", Rec("lcAll"));
        Assert.AreEqual("sk-ant-oat-y", Rec("oauth"));
        var a = Args();
        Assert.AreEqual("Read,WebFetch,WebSearch", a[a.IndexOf("--tools") + 1]);
        var at = a.IndexOf("--allowedTools");
        Assert.AreSequenceEqual(new[] { "Read(./notes/**)", "WebFetch", "WebSearch" }, a.GetRange(at + 1, 3));
        Assert.Contains("--strict-mcp-config", a);
        var u = r.Usage;
        Assert.AreEqual(110, u.InputTokens);
        Assert.AreEqual(5, u.OutputTokens);
        Assert.AreEqual(0, u.CostUsd);
        Assert.AreEqual(100, u.CacheReadTokens);
        Assert.AreEqual(0, u.CacheWriteTokens);
        Assert.IsNotNull(u.ByTask);
        Assert.HasCount(1, u.ByTask);
        var t = u.ByTask["explore"];
        Assert.AreEqual(1, t.Calls);
        Assert.AreEqual(110, t.InputTokens);
        Assert.AreEqual(5, t.OutputTokens);
        Assert.AreEqual(100, t.CacheReadTokens);
    }

    [TestMethod(DisplayName = "道具の要らない頼みには道具を渡さない")]
    public async Task NoTools()
    {
        var head = new ClaudeCodeHead(new ClaudeCodeHeadOptions { Home = _root, Bin = Bin["echo"], Env = PathOnly() });
        await Think(head, Req("reflect"));
        var a = Args();
        Assert.AreEqual("", a[a.IndexOf("--tools") + 1]);
        Assert.DoesNotContain("--allowedTools", a);
    }

    [TestMethod(DisplayName = "サブスクのトークンが通らなければ、付け方つきで弾かれたことにする")]
    public async Task Unauthorized()
    {
        var head = new ClaudeCodeHead(new ClaudeCodeHeadOptions { Home = _root, Bin = Bin["unauthorized"], Env = PathOnly() });
        var e = await Assert.ThrowsExactlyAsync<HeadAccessException>(() => Think(head, Req()));
        Assert.Contains("claude setup-token", e.Blockage.Remedy);
    }

    [TestMethod(DisplayName = "JSON でない出力や、形の無い答えはつまずきにする")]
    public async Task BadOutput()
    {
        var head = new ClaudeCodeHead(new ClaudeCodeHeadOptions { Home = _root, Bin = Bin["notJson"], Env = PathOnly() });
        await Assert.ThrowsAsync<HeadException>(() => Think(head, Req()));
        var head2 = new ClaudeCodeHead(new ClaudeCodeHeadOptions { Home = _root, Bin = Bin["noShape"], Env = PathOnly() });
        var e = await Assert.ThrowsAsync<HeadException>(() => Think(head2, Req()));
        Assert.Contains("形", e.Message);
    }

    [TestMethod(DisplayName = "CLI が無ければ、そう知らせる")]
    public async Task Missing()
    {
        var head = new ClaudeCodeHead(new ClaudeCodeHeadOptions { Home = _root, Bin = Path.Combine(_root, "no-such-claude"), Env = new Dictionary<string, string?>() });
        var e = await Assert.ThrowsExactlyAsync<HeadAccessException>(() => Think(head, Req()));
        Assert.AreEqual("head:claude-code-missing", e.Blockage.Key);
    }

    [TestMethod(DisplayName = "MCP があれば web は足の道具(fetch_url・論文)で読ませ、WebFetch は渡さない")]
    public async Task WithMcp()
    {
        var head = new ClaudeCodeHead(new ClaudeCodeHeadOptions
        {
            Home = _root,
            Bin = Bin["echo"],
            Env = PathOnly(),
            Mcp = new McpLaunch("/usr/bin/bun", ["/app/build/mcp.js"]),
        });
        await Think(head, Req("explore", [X()], allowWeb: true));
        var a = Args();
        Assert.AreEqual("Read,WebSearch", a[a.IndexOf("--tools") + 1]);
        Assert.Contains("mcp__ashi__find_papers", a);
        Assert.DoesNotContain("WebFetch", a);
        var cfg = JsonNode.Parse(a[a.IndexOf("--mcp-config") + 1]);
        Assert.AreEqual("""{"type":"stdio","command":"/usr/bin/bun","args":["/app/build/mcp.js"]}""", cfg!["mcpServers"]!["ashi"]!.ToJsonString());
    }

    // --- C# で足したもの ---

    [TestMethod(DisplayName = "ターンの上限などで止まったら、何で止まったかを残す")]
    public async Task WhyStopped()
    {
        var head = new ClaudeCodeHead(new ClaudeCodeHeadOptions { Home = _root, Bin = Bin["maxTurns"], Env = PathOnly() });
        var e = await Assert.ThrowsExactlyAsync<HeadException>(() => Think(head, Req()));
        Assert.StartsWith("Claude Code がつまずいた(error_max_turns・41 ターン): ", e.Message);
    }

    [TestMethod(DisplayName = "system はファイルで渡し、道具があれば道具の案内を付ける")]
    public async Task SystemHint()
    {
        // 偽物の中でファイルを写す (渡したファイルは終わると消える)
        var bin = FakeClaude("copySys", $$$"""
            while [ $# -gt 0 ]; do if [ "$1" = "--system-prompt-file" ]; then cp "$2" '{{{_rec}}}/system'; fi; shift; done
            cat > /dev/null
            echo '{"structured_output":{}}'
            """);
        var head = new ClaudeCodeHead(new ClaudeCodeHeadOptions { Home = _root, Bin = bin, Env = PathOnly() });
        await Think(head, Req(tools: [X()]));
        var sys = Rec("system");
        Assert.StartsWith("s\n\n道具について: ", sys);
        Assert.Contains("WebFetch で読む", sys);
        Assert.EndsWith("ファイルを書く道具やコマンドは無い。", sys);
    }
}

[TestClass]
public sealed class SubscriptionBlockageTests
{
    [TestMethod(DisplayName = "認証と使用量の上限")]
    public void AuthAndLimit()
    {
        Assert.AreEqual("head:auth", ClaudeCodeHead.SubscriptionBlockage(401, "")!.Key);
        Assert.AreEqual("head:subscription-limit", ClaudeCodeHead.SubscriptionBlockage(429, "Claude AI usage limit reached")!.Key);
        Assert.IsNull(ClaudeCodeHead.SubscriptionBlockage(500, "overloaded"));
    }
}
