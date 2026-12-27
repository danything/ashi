
using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Heads;

namespace Ashi.Tests;

[TestClass]
public sealed class ClaudeHeadTests
{
    private static readonly Func<string, string?> Env = k => k == "ANTHROPIC_API_KEY" ? "sk-ant-api-test" : null;

    private static (ClaudeHead Head, FakeClaudeApi Api, List<TimeSpan> Waits) Make(string model, params Func<HttpResponseMessage>[] replies)
    {
        var api = new FakeClaudeApi(replies);
        var waits = new List<TimeSpan>();
        var head = new ClaudeHead(new ClaudeHeadOptions
        {
            Model = model,
            Http = api.Client(),
            Env = Env,
            Delay = (t, _) =>
            {
                waits.Add(t);
                return Task.CompletedTask;
            },
        });
        return (head, api, waits);
    }

    private static Task<ThinkResult<JsonNode>> Think(ClaudeHead head, ThinkRequest? req = null) =>
        head.ThinkJson(req ?? new ThinkRequest { Task = "t", System = "s", Prompt = "p", Schema = Json.Obj("""{"type":"object"}""") });

    private static Func<HttpResponseMessage> Ok(string model, JsonObject usage) =>
        FakeClaudeApi.Stream(model, "end_turn", FakeClaudeApi.Text("""{"ok":true}"""), usage);

    // --- tests/claude-head.test.ts (ClaudeHead の料金) ---

    [TestMethod(DisplayName = "Haiku 5.5 はプロンプトが 10 万トークン以下なら入力 0.1・出力 0.5 ドル")]
    public async Task HaikuShortPrompt()
    {
        var (head, _, _) = Make("claude-haiku-5-5", Ok("claude-haiku-5-5", new JsonObject { ["input_tokens"] = 100_000, ["output_tokens"] = 1_000_000 }));
        var r = await Think(head);
        Assert.AreEqual(0.01 + 0.5, r.Usage.CostUsd, 1e-6);
    }

    [TestMethod(DisplayName = "Haiku 5.5 はプロンプトが 10 万トークンを超えたら入力 0.5・出力 2.5 ドル(キャッシュの読みは 0.1 倍)")]
    public async Task HaikuLongPrompt()
    {
        var (head, _, _) = Make("claude-haiku-5-5", Ok("claude-haiku-5-5", new JsonObject
        {
            ["input_tokens"] = 1_000,
            ["cache_read_input_tokens"] = 1_000_000,
            ["output_tokens"] = 1_000_000,
        }));
        var r = await Think(head);
        Assert.AreEqual(0.0005 + 0.05 + 2.5, r.Usage.CostUsd, 1e-6);
    }

    // --- ここから下は C# で足したもの (SDK の代わりに自分で叩くようになった所) ---

    [TestMethod(DisplayName = "Fable 5.2 は入力 8・出力 40・キャッシュの読み 0.2 ドル、Sonnet 5.5 のキャッシュの読みは 0.1 ドル")]
    public async Task NewPrices()
    {
        var usage = new JsonObject { ["input_tokens"] = 1_000_000, ["output_tokens"] = 1_000_000, ["cache_read_input_tokens"] = 1_000_000 };
        var (fable, _, _) = Make("claude-fable-5-2", Ok("claude-fable-5-2", usage));
        Assert.AreEqual(8 + 40 + 0.2, (await Think(fable)).Usage.CostUsd, 1e-6);
        var (sonnet, _, _) = Make("claude-sonnet-5-5", Ok("claude-sonnet-5-5", usage));
        var r = await Think(sonnet);
        // 5.6 は 5.5 と同じ料金。5.5 の行は、替える前の設定と答え直した先の計算に要る
        foreach (var (model, usd) in new[] { ("claude-opus-5-6", 24.2), ("claude-opus-5-5", 24.2), ("claude-sonnet-5-6", 12.1) })
        {
            var (h, _, _) = Make(model, Ok(model, usage));
            Assert.AreEqual(usd, (await Think(h)).Usage.CostUsd, 1e-6, model);
        }
        Assert.AreEqual(2 + 10 + 0.1, r.Usage.CostUsd, 1e-6);
        Assert.AreEqual(2_000_000, r.Usage.InputTokens);
        Assert.AreEqual(1_000_000, r.Usage.CacheReadTokens);
        Assert.IsNotNull(r.Usage.ByTask);
        Assert.AreEqual(1, r.Usage.ByTask["t"].Calls);
    }

    [TestMethod(DisplayName = "要求の形: 構造化出力・strict な道具・キャッシュ・adaptive・effort・fallbacks・web 検索の版")]
    public async Task RequestShape()
    {
        var (head, api, _) = Make("claude-opus-5-6", Ok("claude-opus-5-6", []));
        await Think(head, new ThinkRequest
        {
            Task = "explore",
            System = "sys",
            History = [new Turn("user", "前"), new Turn("assistant", "答え")],
            Prompt = "p",
            Schema = Json.Obj("""{"type":"object"}"""),
            Tools = [EchoTool("x")],
            AllowWeb = true,
        });
        var (req, body) = api.Requests[0];
        Assert.AreEqual("https://api.anthropic.com/v1/messages", req.RequestUri!.ToString());
        Assert.AreEqual("2026-10-21", req.Headers.GetValues("anthropic-version").Single());
        Assert.AreEqual("server-side-fallback-2026-07-01", req.Headers.GetValues("anthropic-beta").Single());
        Assert.AreEqual("Bearer", req.Headers.Authorization!.Scheme);
        Assert.AreEqual("claude-opus-5-6", body["model"]!.GetValue<string>());
        Assert.AreEqual(64000, body["max_tokens"]!.GetValue<int>());
        Assert.AreEqual("default", body["fallbacks"]!.GetValue<string>());
        Assert.AreEqual("ephemeral", body["cache_control"]!["type"]!.GetValue<string>());
        Assert.AreEqual("adaptive", body["thinking"]!["type"]!.GetValue<string>());
        Assert.AreEqual("high", body["output_config"]!["effort"]!.GetValue<string>());
        Assert.AreEqual("json_schema", body["output_config"]!["format"]!["type"]!.GetValue<string>());
        Assert.AreEqual("""{"type":"object"}""", body["output_config"]!["format"]!["schema"]!.ToJsonString());
        Assert.AreEqual("sys", body["system"]!.GetValue<string>());
        Assert.IsTrue(body["stream"]!.GetValue<bool>());
        var messages = body["messages"]!.AsArray();
        Assert.HasCount(3, messages);
        Assert.AreEqual("assistant", messages[1]!["role"]!.GetValue<string>());
        var tools = body["tools"]!.AsArray();
        Assert.IsTrue(tools[0]!["strict"]!.GetValue<bool>());
        Assert.AreEqual("web_search_20260318", tools[1]!["type"]!.GetValue<string>());
        Assert.AreEqual(5, tools[1]!["max_uses"]!.GetValue<int>());
        Assert.AreEqual("auto", body["tool_choice"]!["type"]!.GetValue<string>());
    }

    [TestMethod(DisplayName = "道具の往復: 並べて呼ばれた道具の結果を 1 つの user にまとめて返し、知らない道具と失敗は is_error")]
    public async Task ToolRoundTrip()
    {
        var calls = new JsonArray
        {
            new JsonObject { ["type"] = "text", ["text"] = "調べる" },
            new JsonObject { ["type"] = "tool_use", ["id"] = "tu_1", ["name"] = "x", ["input"] = new JsonObject { ["q"] = "a" } },
            new JsonObject { ["type"] = "tool_use", ["id"] = "tu_2", ["name"] = "nope", ["input"] = new JsonObject() },
            new JsonObject { ["type"] = "tool_use", ["id"] = "tu_3", ["name"] = "boom", ["input"] = new JsonObject() },
        };
        var (head, api, _) = Make("claude-opus-5-6",
            FakeClaudeApi.Stream("claude-opus-5-6", "tool_use", calls),
            Ok("claude-opus-5-6", []));
        var r = await Think(head, new ThinkRequest
        {
            Task = "t",
            System = "s",
            Prompt = "p",
            Schema = Json.Obj("{}"),
            Tools = [EchoTool("x"), FailTool("boom")],
        });
        Assert.IsTrue(r.Output["ok"]!.GetValue<bool>());
        Assert.HasCount(2, api.Requests);
        var messages = api.Requests[1].Body["messages"]!.AsArray();
        Assert.HasCount(3, messages);
        var assistant = messages[1]!["content"]!.AsArray();
        Assert.AreEqual("""{"q":"a"}""", assistant[1]!["input"]!.ToJsonString());
        var results = messages[2]!["content"]!.AsArray();
        Assert.HasCount(3, results);
        Assert.AreEqual("tu_1", results[0]!["tool_use_id"]!.GetValue<string>());
        Assert.AreEqual("""x:{"q":"a"}""", results[0]!["content"]!.GetValue<string>());
        Assert.IsNull(results[0]!["is_error"]);
        Assert.AreEqual("nope という道具は無い", results[1]!["content"]!.GetValue<string>());
        Assert.IsTrue(results[1]!["is_error"]!.GetValue<bool>());
        Assert.AreEqual("壊れた", results[2]!["content"]!.GetValue<string>());
        Assert.IsTrue(results[2]!["is_error"]!.GetValue<bool>());
        Assert.AreEqual(2, r.Usage.ByTask!["t"].Calls);
    }

    [TestMethod(DisplayName = "往復の上限に来たら道具を取り上げ、最後の道具の結果に TIRED_NOTE を添える")]
    public async Task TiredNote()
    {
        var calls = new JsonArray { new JsonObject { ["type"] = "tool_use", ["id"] = "tu_1", ["name"] = "x", ["input"] = new JsonObject() } };
        var (head, api, _) = Make("claude-opus-5-6",
            FakeClaudeApi.Stream("claude-opus-5-6", "tool_use", calls),
            Ok("claude-opus-5-6", []));
        await Think(head, new ThinkRequest { Task = "t", System = "s", Prompt = "p", Schema = Json.Obj("{}"), Tools = [EchoTool("x")], MaxToolRounds = 1 });
        Assert.AreEqual("auto", api.Requests[0].Body["tool_choice"]!["type"]!.GetValue<string>());
        var second = api.Requests[1].Body;
        Assert.AreEqual("none", second["tool_choice"]!["type"]!.GetValue<string>());
        var last = second["messages"]!.AsArray()[^1]!["content"]!.AsArray();
        Assert.AreEqual("tool_result", last[0]!["type"]!.GetValue<string>());
        Assert.AreEqual(ClaudeHead.TiredNote, last[1]!["text"]!.GetValue<string>());
    }

    [TestMethod(DisplayName = "web 検索と足の道具を一緒に呼ばれて上限に来たら、TIRED_NOTE は tool_result の中に書く(ほかのブロックは 400)")]
    public async Task TiredNoteWithPendingSearch()
    {
        var calls = new JsonArray
        {
            new JsonObject { ["type"] = "server_tool_use", ["id"] = "srv_1", ["name"] = "web_search", ["input"] = new JsonObject { ["query"] = "q" } },
            new JsonObject { ["type"] = "tool_use", ["id"] = "tu_1", ["name"] = "x", ["input"] = new JsonObject() },
        };
        var (head, api, _) = Make("claude-opus-5-6",
            FakeClaudeApi.Stream("claude-opus-5-6", "tool_use", calls),
            // 形に合わず送り直しても、添え書きは重ならない
            FakeClaudeApi.Stream("claude-opus-5-6", "schema_enforcement_failed", []),
            Ok("claude-opus-5-6", []));
        await Think(head, new ThinkRequest { Task = "t", System = "s", Prompt = "p", Schema = Json.Obj("{}"), Tools = [EchoTool("x")], AllowWeb = true, MaxToolRounds = 1 });
        Assert.AreEqual(api.Requests[1].Body["messages"]!.ToJsonString(), api.Requests[2].Body["messages"]!.ToJsonString());
        var last = api.Requests[1].Body["messages"]!.AsArray()[^1]!["content"]!.AsArray();
        Assert.HasCount(1, last);
        Assert.AreEqual("tool_result", last[0]!["type"]!.GetValue<string>());
        Assert.EndsWith(ClaudeHead.TiredNote, last[0]!["content"]!.GetValue<string>());
    }

    [TestMethod(DisplayName = "schema_enforcement_failed は応答を捨てて 1 回だけ送り直す。道具は動かさず、使った額は数える")]
    public async Task SchemaEnforcementFailed()
    {
        var ran = 0;
        var tool = new Tool
        {
            Name = "x",
            Description = "d",
            InputSchema = [],
            Run = (_, _) =>
            {
                ran++;
                return Task.FromResult("");
            },
        };
        var cut = new JsonArray { new JsonObject { ["type"] = "tool_use", ["id"] = "tu_1", ["name"] = "x", ["input"] = new JsonObject() } };
        var usage = new JsonObject { ["output_tokens"] = 1_000_000 };
        var failed = FakeClaudeApi.Stream("claude-opus-5-6", "schema_enforcement_failed", cut, usage);
        var req = new ThinkRequest { Task = "t", System = "s", Prompt = "p", Schema = Json.Obj("{}"), Tools = [tool] };
        var (head, api, _) = Make("claude-opus-5-6", failed, Ok("claude-opus-5-6", usage));
        var r = await Think(head, req);
        Assert.AreEqual(40, r.Usage.CostUsd, 1e-6);
        Assert.AreEqual(0, ran);
        Assert.HasCount(1, api.Requests[1].Body["messages"]!.AsArray());

        var (never, neverApi, _) = Make("claude-opus-5-6", failed);
        var e = await Assert.ThrowsExactlyAsync<HeadException>(() => Think(never, req));
        Assert.AreEqual("答えが決めた形に合わなかった", e.Message);
        Assert.HasCount(2, neverApi.Requests);
        Assert.AreEqual(40, e.Usage.CostUsd, 1e-6);
    }

    [TestMethod(DisplayName = "pause_turn は assistant をそのまま戻して続けさせ、5 回を超えたらつまずき")]
    public async Task PauseTurn()
    {
        var paused = new JsonArray
        {
            new JsonObject { ["type"] = "server_tool_use", ["id"] = "srv_1", ["name"] = "web_search", ["input"] = new JsonObject { ["query"] = "q" } },
            new JsonObject { ["type"] = "web_search_tool_result", ["tool_use_id"] = "srv_1", ["content"] = new JsonArray() },
        };
        var (head, api, _) = Make("claude-opus-5-6",
            FakeClaudeApi.Stream("claude-opus-5-6", "pause_turn", paused),
            Ok("claude-opus-5-6", []));
        await Think(head);
        var echoed = api.Requests[1].Body["messages"]!.AsArray()[1]!;
        Assert.AreEqual("assistant", echoed["role"]!.GetValue<string>());
        Assert.AreEqual("web_search_tool_result", echoed["content"]![1]!["type"]!.GetValue<string>());
        Assert.AreEqual("""{"query":"q"}""", echoed["content"]![0]!["input"]!.ToJsonString());

        var (forever, _, _) = Make("claude-opus-5-6", FakeClaudeApi.Stream("claude-opus-5-6", "pause_turn", paused));
        var e = await Assert.ThrowsExactlyAsync<HeadException>(() => Think(forever));
        Assert.AreEqual("web 検索が終わらない", e.Message);
    }

    [TestMethod(DisplayName = "fallback のブロックより前の thinking・tool_use・知らないブロックは返さず、そこの道具も呼ばない")]
    public async Task FallbackEcho()
    {
        var content = new JsonArray
        {
            new JsonObject { ["type"] = "thinking", ["signature"] = "sig" },
            new JsonObject { ["type"] = "text", ["text"] = "途中" },
            new JsonObject { ["type"] = "tool_use", ["id"] = "tu_old", ["name"] = "x", ["input"] = new JsonObject() },
            new JsonObject { ["type"] = "server_tool_use", ["id"] = "srv_lonely", ["name"] = "web_search", ["input"] = new JsonObject() },
            new JsonObject { ["type"] = "mystery", ["data"] = "?" },
            new JsonObject { ["type"] = "fallback", ["from"] = new JsonObject { ["model"] = "claude-opus-5-6" }, ["to"] = new JsonObject { ["model"] = "claude-opus-4-8" } },
            new JsonObject { ["type"] = "thinking", ["signature"] = "sig2" },
            new JsonObject { ["type"] = "tool_use", ["id"] = "tu_new", ["name"] = "x", ["input"] = new JsonObject() },
        };
        var ran = new List<string>();
        var tool = new Tool
        {
            Name = "x",
            Description = "",
            InputSchema = [],
            Run = (_, _) =>
            {
                ran.Add("x");
                return Task.FromResult("ok");
            },
        };
        var (head, api, _) = Make("claude-opus-5-6",
            FakeClaudeApi.Stream("claude-opus-4-8", "tool_use", content),
            Ok("claude-opus-4-8", []));
        await Think(head, new ThinkRequest { Task = "t", System = "s", Prompt = "p", Schema = Json.Obj("{}"), Tools = [tool] });
        Assert.HasCount(1, ran);
        var messages = api.Requests[1].Body["messages"]!.AsArray();
        var types = messages[1]!["content"]!.AsArray().Select(b => b?["type"]?.GetValue<string>()).ToList();
        Assert.AreSequenceEqual(new[] { "text", "fallback", "thinking", "tool_use" }, types);
        Assert.AreEqual("tu_new", messages[2]!["content"]![0]!["tool_use_id"]!.GetValue<string>());
    }

    [TestMethod(DisplayName = "断られたら分類を、長すぎたらそう言う。JSON でない答えはつまずき")]
    public async Task StopReasons()
    {
        var (refused, _, _) = Make("claude-opus-5-6", FakeClaudeApi.Stream("claude-opus-5-6", "refusal", [], stopDetails: new JsonObject { ["type"] = "refusal", ["category"] = "cyber" }));
        Assert.AreEqual("頭が断った(cyber)", (await Assert.ThrowsExactlyAsync<HeadException>(() => Think(refused))).Message);
        var (noCategory, _, _) = Make("claude-opus-5-6", FakeClaudeApi.Stream("claude-opus-5-6", "refusal", []));
        Assert.AreEqual("頭が断った(分類なし)", (await Assert.ThrowsExactlyAsync<HeadException>(() => Think(noCategory))).Message);
        var (cut, _, _) = Make("claude-opus-5-6", FakeClaudeApi.Stream("claude-opus-5-6", "max_tokens", FakeClaudeApi.Text("{")));
        Assert.AreEqual("答えが長すぎて途中で切れた", (await Assert.ThrowsExactlyAsync<HeadException>(() => Think(cut))).Message);
        var (prose, _, _) = Make("claude-opus-5-6", FakeClaudeApi.Stream("claude-opus-5-6", "end_turn", FakeClaudeApi.Text("ふつうの文")));
        Assert.AreEqual("答えが JSON ではない: ふつうの文", (await Assert.ThrowsExactlyAsync<HeadException>(() => Think(prose))).Message);
    }

    [TestMethod(DisplayName = "529・5xx・流れの途中の overloaded・切れた流れは 2 回までやり直す")]
    public async Task Retries()
    {
        var (head, api, waits) = Make("claude-opus-5-6",
            FakeClaudeApi.Error(529, "overloaded_error", "Overloaded"),
            FakeClaudeApi.Stream("claude-opus-5-6", "end_turn", FakeClaudeApi.Text("""{"ok":true}"""), errorType: "overloaded_error"),
            Ok("claude-opus-5-6", []));
        var r = await Think(head);
        Assert.IsTrue(r.Output["ok"]!.GetValue<bool>());
        Assert.HasCount(3, api.Requests);
        Assert.HasCount(2, waits);

        var (cut, cutApi, _) = Make("claude-opus-5-6",
            FakeClaudeApi.Stream("claude-opus-5-6", "end_turn", FakeClaudeApi.Text("{}"), cutBeforeStop: true),
            Ok("claude-opus-5-6", []));
        await Think(cut);
        Assert.HasCount(2, cutApi.Requests);

        var (down, downApi, _) = Make("claude-opus-5-6", FakeClaudeApi.Error(500, "api_error", "Internal"));
        var e = await Assert.ThrowsExactlyAsync<ClaudeApiException>(() => Think(down));
        Assert.AreEqual(500, e.Status);
        Assert.HasCount(3, downApi.Requests);
    }

    [TestMethod(DisplayName = "鍵が通らなければやり直さず、直し方つきで弾かれたことにする")]
    public async Task AuthIsBlockage()
    {
        var (head, api, waits) = Make("claude-opus-5-6", FakeClaudeApi.Error(401, "authentication_error", "invalid x-api-key"));
        var e = await Assert.ThrowsExactlyAsync<HeadAccessException>(() => Think(head));
        Assert.AreEqual("head:auth", e.Blockage.Key);
        Assert.HasCount(1, api.Requests);
        Assert.IsEmpty(waits);
        Assert.IsNotNull(e.Blockage.Detail);
        Assert.Contains("invalid x-api-key", e.Blockage.Detail);
        Assert.DoesNotContain("sk-ant-api-test", e.Blockage.Detail);
    }

    private static Tool EchoTool(string name) => new()
    {
        Name = name,
        Description = "d",
        InputSchema = Json.Obj("""{"type":"object","properties":{},"additionalProperties":false}"""),
        Run = (input, _) => Task.FromResult($"{name}:{input.GetRawText()}"),
    };

    private static Tool FailTool(string name) => new()
    {
        Name = name,
        Description = "d",
        InputSchema = [],
        Run = (_, _) => throw new InvalidOperationException("壊れた"),
    };
}
