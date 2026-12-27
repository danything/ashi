using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Heads;

public sealed record ClaudeHeadOptions
{
    public string? Model { get; init; }
    /// <summary>low / medium / high / xhigh / max</summary>
    public string? Effort { get; init; }
    /// <summary>API を叩く HttpClient (テストでは偽の HttpMessageHandler を持つもの)。既定は <see cref="ClaudeClient.DefaultHttp"/></summary>
    public HttpClient? Http { get; init; }
    /// <summary>環境変数の読み方 (ANTHROPIC_API_KEY・ANTHROPIC_BASE_URL)。既定は Environment</summary>
    public Func<string, string?>? Env { get; init; }
    /// <summary>やり直す前の待ち方 (テストで待たないため)</summary>
    public Func<TimeSpan, CancellationToken, Task>? Delay { get; init; }

    public bool Equals(ClaudeHeadOptions? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

/// <summary>頭の既定。Claude の Messages API を道具の往復込みで 1 回の think にまとめる (head/claude.ts)</summary>
public sealed partial class ClaudeHead : IHead
{
    /// <summary>
    /// 1M トークンあたりのドル (入力, 出力, キャッシュの読み)。キャッシュの読みを書いていなければ入力の 0.1 倍、
    /// 書きは 1.25 倍
    /// </summary>
    private static readonly Dictionary<string, (double In, double Out, double? Read)> Prices = new()
    {
        ["claude-fable-5-2"] = (8, 40, 0.2),
        ["claude-fable-5-1"] = (10, 50, 0.25),
        ["claude-fable-5"] = (10, 50, null),
        ["claude-opus-5-6"] = (4, 20, 0.2),
        ["claude-opus-5-5"] = (4, 20, 0.2),
        ["claude-opus-5"] = (5, 25, null),
        ["claude-opus-4-8"] = (5, 25, null),
        ["claude-sonnet-5-6"] = (2, 10, 0.1),
        ["claude-sonnet-5-5"] = (2, 10, 0.1),
        ["claude-sonnet-5"] = (2, 10, null),
        ["claude-haiku-5-5"] = (0.1, 0.5, null),
        ["claude-haiku-4-5"] = (1, 5, null),
    };

    /// <summary>
    /// プロンプト (入力・キャッシュの読み書きの合計) が over トークンを超えたら、別の料金になるモデル。
    /// Haiku 5.5 は 10 万トークンを超えると入力 0.5・出力 2.5 ドル
    /// </summary>
    private static readonly Dictionary<string, (long Over, double In, double Out)> LongPromptPrices = new()
    {
        ["claude-haiku-5-5"] = (100_000, 0.5, 2.5),
    };

    /// <summary>web 検索は 1,000 回で 10 ドル</summary>
    private const double WebSearchUsd = 0.01;

    /// <summary>
    /// 拒否されたら分類に合わせて別のモデルで答え直させる (サーバー側)。Opus 5 の既定の作法。
    /// Haiku 5.5 には答え直す先が無く、"default" なら断られたまま返る (配列で名指しすると 400)
    /// </summary>
    private const string FallbackBeta = "server-side-fallback-2026-07-01";

    /// <summary>サーバー側の web 検索の道具 (動的な絞り込みつきの版)</summary>
    public const string WebSearchType = "web_search_20260318";

    /// <summary>往復か額の上限に来て道具を取り上げたときに、最後の道具の結果に添える</summary>
    public const string TiredNote =
        "(足から: この歩みで使える道具の往復か額の上限に来たので、道具はもう使えません。ここまでに読んだことで、答えの形のすべての欄を中身のある文で埋めてください。分からなかったことは分からなかったと書いてください(found や answered の欄があれば、そこにも正直に。incomplete の欄があり、今回は何も新しく確かめられず、前のノートや記憶を束ね直しただけなら、incomplete を true、answered を false に)。埋め草の文字(x や dummy)は書かないでください)";

    /// <summary>サーバー側の道具 (web 検索) が途中で止まったときに続けさせる回数の上限</summary>
    private const int MaxContinuations = 5;

    /// <summary>
    /// 答えか道具の引数が決めた形に合わずに止まった (schema_enforcement_failed。5.6 から) とき、送り直す回数の上限
    /// </summary>
    private const int MaxSchemaRetries = 1;

    public string Name { get; }
    private readonly string _effort;
    private readonly ClaudeClient _client;

    public ClaudeHead(ClaudeHeadOptions? opts = null)
    {
        opts ??= new ClaudeHeadOptions();
        Name = opts.Model ?? "claude-opus-5-6";
        _effort = opts.Effort ?? "high";
        _client = new ClaudeClient(opts.Http ?? ClaudeClient.DefaultHttp, opts.Env ?? Environment.GetEnvironmentVariable, opts.Delay);
    }

    public async Task<ThinkResult<JsonNode>> ThinkJson(ThinkRequest req, CancellationToken ct = default)
    {
        var tools = req.Tools ?? [];
        var byName = new Dictionary<string, Tool>();
        foreach (var t in tools) byName[t.Name] = t;
        var apiTools = new JsonArray();
        foreach (var t in tools)
            apiTools.Put(new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["input_schema"] = t.InputSchema.DeepClone(),
                ["strict"] = true,
            });
        if (req.AllowWeb)
            apiTools.Put(new JsonObject { ["type"] = WebSearchType, ["name"] = "web_search", ["max_uses"] = 5 });

        var messages = new JsonArray();
        foreach (var t in req.History ?? []) messages.Put(new JsonObject { ["role"] = t.Role, ["content"] = t.Text });
        messages.Put(new JsonObject { ["role"] = "user", ["content"] = req.Prompt });
        var usage = Usage.None();
        var rounds = 0;
        var continuations = 0;
        var schemaRetries = 0;

        while (true)
        {
            // 往復か額の上限に来たら道具を取り上げ、ここまでで答えさせる
            var tired = rounds >= (req.MaxToolRounds ?? 8) || (req.MaxCostUsd is { } max && usage.CostUsd >= max);
            // 道具を取り上げるときは、そう伝えてから答えさせる。黙って取り上げると、答えの欄を「x」「(dummy)」
            // のような埋め草で返し、空のノートで問いが閉じていた (2026-10-18〜22 に 8 本)
            if (tired
                && apiTools.Count > 0
                && messages.Count > 0 && messages[^1] is JsonObject last
                && BlockBuilder.Str(last["role"]) == "user"
                && last["content"] is JsonArray lastContent
                && !lastContent.Any(b => BlockBuilder.Str(b?["type"]) == "text"))
            {
                // web 検索と足の道具を一緒に呼ばれたときは、web 検索の結果がまだ無い。続きに置けるのは tool_result
                // だけ (ほかのブロックがあると 400) なので、最後の道具の結果の中に書く
                if (messages.Count > 1 && HasPendingServerTool(messages[^2]?["content"] as JsonArray) && lastContent[^1] is JsonObject lastResult)
                {
                    // 送り直しでもう一度通っても、重ねて書かない
                    var said = BlockBuilder.Str(lastResult["content"]) ?? "";
                    if (!said.EndsWith(TiredNote, StringComparison.Ordinal)) lastResult["content"] = $"{said}\n\n{TiredNote}";
                }
                else
                    lastContent.Put(new JsonObject { ["type"] = "text", ["text"] = TiredNote });
            }
            var body = new JsonObject
            {
                ["model"] = Name,
                // 考える分も max_tokens に数える (5.6 は考えるのを止められない)。長いのでストリームで受ける
                ["max_tokens"] = 64000,
                ["fallbacks"] = "default",
                ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
                ["thinking"] = new JsonObject { ["type"] = "adaptive" },
                ["output_config"] = new JsonObject
                {
                    ["effort"] = _effort,
                    ["format"] = new JsonObject { ["type"] = "json_schema", ["schema"] = req.Schema.DeepClone() },
                },
                ["system"] = req.System,
                ["messages"] = messages.DeepClone(),
                ["stream"] = true,
            };
            if (apiTools.Count > 0)
            {
                body["tools"] = apiTools.DeepClone();
                body["tool_choice"] = new JsonObject { ["type"] = tired ? "none" : "auto" };
            }
            var res = await Create(usage, body, ct);
            usage = Usage.Add(usage, Price(res, req.Task));

            switch (res.StopReason)
            {
                case "refusal":
                    throw new HeadException($"頭が断った({BlockBuilder.Str(res.StopDetails?["category"]) ?? "分類なし"})", usage);
                case "max_tokens":
                    throw new HeadException("答えが長すぎて途中で切れた", usage);
                case "schema_enforcement_failed":
                    // 途中で切れた JSON や道具の呼び出しが入っている。応答は捨て (履歴にも入れない)、同じ要求を送り直す
                    if (++schemaRetries > MaxSchemaRetries) throw new HeadException("答えが決めた形に合わなかった", usage);
                    continue;
                case "pause_turn":
                    // web 検索の途中。続きを頼むときは assistant をそのまま戻すだけ
                    if (++continuations > MaxContinuations) throw new HeadException("web 検索が終わらない", usage);
                    messages.Put(new JsonObject { ["role"] = "assistant", ["content"] = Echo(res.Content) });
                    continue;
                case "tool_use":
                    {
                        rounds++;
                        var echoed = Echo(res.Content);
                        messages.Put(new JsonObject { ["role"] = "assistant", ["content"] = echoed });
                        var calls = echoed.OfType<JsonObject>().Where(b => BlockBuilder.Str(b["type"]) == "tool_use").ToList();
                        // 並べて呼ばれた道具の結果は 1 つの user にまとめて返す
                        var results = await Task.WhenAll(calls.Select(call => RunTool(call, byName, ct)));
                        messages.Put(new JsonObject { ["role"] = "user", ["content"] = new JsonArray([.. results]) });
                        continue;
                    }
                default:
                    {
                        var text = string.Concat(res.Content.OfType<JsonObject>()
                            .Where(b => BlockBuilder.Str(b["type"]) == "text")
                            .Select(b => BlockBuilder.Str(b["text"])));
                        JsonNode? output;
                        try { output = JsonNode.Parse(text); }
                        catch (JsonException) { output = null; }
                        // JSON.parse("null") は通るが、型にできないので JSON でないのと同じに扱う
                        if (output is null) throw new HeadException($"答えが JSON ではない: {Slice(text, 200)}", usage);
                        return new ThinkResult<JsonNode>(output, usage);
                    }
            }
        }
    }

    /// <summary>応答に、結果のまだ無いサーバー側の道具 (web 検索) の呼び出しが残っているか</summary>
    private static bool HasPendingServerTool(JsonArray? content)
    {
        if (content is null) return false;
        var answered = content.Select(b => BlockBuilder.Str(b?["tool_use_id"])).OfType<string>().ToHashSet();
        return content.Any(b => BlockBuilder.Str(b?["type"]) == "server_tool_use" && !answered.Contains(BlockBuilder.Str(b?["id"]) ?? ""));
    }

    private static async Task<JsonNode> RunTool(JsonObject call, Dictionary<string, Tool> byName, CancellationToken ct)
    {
        var id = BlockBuilder.Str(call["id"]);
        var name = BlockBuilder.Str(call["name"]) ?? "";
        if (!byName.TryGetValue(name, out var tool))
            return new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["content"] = $"{name} という道具は無い", ["is_error"] = true };
        try
        {
            var input = JsonSerializer.SerializeToElement(call["input"], HeadJson.Default.JsonNode);
            return new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["content"] = await tool.Run(input, ct) };
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["content"] = e.Message, ["is_error"] = true };
        }
    }

    /// <summary>
    /// 応答のブロックを次の要求に返す形にする。ふつうは受け取ったまま。
    /// サーバー側で別のモデルに答え直させた (fallback のブロックがある) ときは、最後の fallback より前の
    /// thinking・redacted_thinking・tool_use・結果の無い server_tool_use・知らないブロックを落とす
    /// (API の決まり。fallback のブロックは位置を変えずに残す)
    /// </summary>
    internal static JsonArray Echo(JsonArray content)
    {
        var blocks = content.Select(b => b?.DeepClone()).OfType<JsonObject>().ToList();
        var boundary = blocks.FindLastIndex(b => BlockBuilder.Str(b["type"]) == "fallback");
        if (boundary < 0) return new JsonArray([.. blocks]);
        // 結果の付いた server_tool_use (結果のブロックは tool_use_id で引き当てる)
        var answered = blocks
            .Select(b => BlockBuilder.Str(b["tool_use_id"]))
            .OfType<string>()
            .ToHashSet();
        var paired = new HashSet<string>();
        for (var i = 0; i < boundary; i++)
            if (BlockBuilder.Str(blocks[i]["type"]) == "server_tool_use" && BlockBuilder.Str(blocks[i]["id"]) is { } sid && answered.Contains(sid))
                paired.Add(sid);
        var output = new JsonArray();
        for (var i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            if (i < boundary)
            {
                var type = BlockBuilder.Str(b["type"]);
                var keep = type switch
                {
                    "text" or "fallback" => true,
                    "server_tool_use" => BlockBuilder.Str(b["id"]) is { } sid && paired.Contains(sid),
                    _ => BlockBuilder.Str(b["tool_use_id"]) is { } rid && paired.Contains(rid),
                };
                if (!keep) continue;
            }
            output.Put(b);
        }
        return output;
    }

    /// <summary>API を呼ぶ。鍵・課金・権限で弾かれたら、人が直せる形 (HeadAccessException) に言い換える</summary>
    private async Task<ClaudeMessage> Create(Usage usage, JsonObject body, CancellationToken ct)
    {
        try
        {
            return await _client.Stream(body, [FallbackBeta], ct);
        }
        catch (Exception e) when (ClaudeBlockage(e) is { } b)
        {
            throw new HeadAccessException(b.Title, usage, b);
        }
    }

    private Usage Price(ClaudeMessage res, string task)
    {
        var u = res.Usage;
        var input = BlockBuilder.Long(u["input_tokens"]);
        var output = BlockBuilder.Long(u["output_tokens"]);
        var cacheRead = BlockBuilder.Long(u["cache_read_input_tokens"]);
        var cacheWrite = BlockBuilder.Long(u["cache_creation_input_tokens"]);
        double inUsd, outUsd, readUsd;
        if ((LongPromptPrices.TryGetValue(res.Model, out var lp) || LongPromptPrices.TryGetValue(Name, out lp))
            && input + cacheRead + cacheWrite > lp.Over)
        {
            (inUsd, outUsd, readUsd) = (lp.In, lp.Out, lp.In * 0.1);
        }
        else
        {
            var p = Prices.TryGetValue(res.Model, out var a) ? a : Prices.TryGetValue(Name, out var c) ? c : (5, 25, null);
            (inUsd, outUsd, readUsd) = (p.In, p.Out, p.Read ?? p.In * 0.1);
        }
        var searches = BlockBuilder.Long((u["server_tool_use"] as JsonObject)?["web_search_requests"]);
        var costUsd = (input * inUsd + cacheRead * readUsd + cacheWrite * inUsd * 1.25 + output * outUsd) / 1_000_000
            + searches * WebSearchUsd;
        return Usage.ForTask(task, new Usage
        {
            InputTokens = input + cacheRead + cacheWrite,
            OutputTokens = output,
            CostUsd = costUsd,
            CacheReadTokens = cacheRead,
            CacheWriteTokens = cacheWrite,
        });
    }

    internal static string Slice(string s, int n) => s.Length <= n ? s : s[..n];

    private const string ConsoleUrl = "https://platform.claude.com";

    [GeneratedRegex("credit balance|billing|purchase credits", RegexOptions.IgnoreCase)]
    private static partial Regex BillingPattern();

    [GeneratedRegex("web.?search", RegexOptions.IgnoreCase)]
    private static partial Regex WebSearchPattern();

    /// <summary>Claude API のエラーのうち、人が権限や鍵を足せば直るもの (claudeBlockage)</summary>
    public static Blockage? ClaudeBlockage(Exception e)
    {
        if (e is not ClaudeApiException api) return null;
        var msg = api.Message;
        if (api.Status == 401)
        {
            // サブスク (Pro / Max) の OAuth トークン (claude setup-token が出すもの) は API キーとして通らない
            if (Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")?.StartsWith("sk-ant-oat", StringComparison.Ordinal) == true)
            {
                return new Blockage
                {
                    Key = "head:auth",
                    Title = "Claude のサブスクのトークンが入っている(API キーではない)",
                    Detail = msg,
                    Remedy = $"`sk-ant-oat` で始まるのは Claude Code のサブスク用のトークンで、Messages API には使えない。{ConsoleUrl}/settings/keys で従量課金の API キー(`sk-ant-api` で始まる)を作って差し替える。",
                };
            }
            return new Blockage
            {
                Key = "head:auth",
                Title = "Claude API の鍵が通らない",
                Detail = msg,
                Remedy = $"{ConsoleUrl}/settings/keys で API キーを作り、サーバーの環境変数 `ANTHROPIC_API_KEY` に入れて再起動する(クラスタなら Infisical の値を差し替えて rollout restart)。",
            };
        }
        if (BillingPattern().IsMatch(msg))
        {
            return new Blockage
            {
                Key = "head:billing",
                Title = "Claude API の残高が足りない",
                Detail = msg,
                Remedy = $"{ConsoleUrl}/settings/billing でクレジットを足す(自動チャージも設定できる)。Ashi の 1 日の上限は設定の画面で変えられる。",
            };
        }
        if (WebSearchPattern().IsMatch(msg) && api.Status is 403 or 400)
        {
            return new Blockage
            {
                Key = "head:web-search",
                Title = "Claude の web 検索が組織で許可されていない",
                Detail = msg,
                Remedy = $"{ConsoleUrl}/settings/privacy(組織の設定)で web search を有効にする。使わせないなら設定の画面の JSON で allowWeb を false にする。",
            };
        }
        if (api.Status == 403)
        {
            return new Blockage
            {
                Key = "head:permission",
                Title = "Claude API で権限が足りない",
                Detail = msg,
                Remedy = $"API キーの属するワークスペースで、設定のモデル(既定 claude-opus-5-6)が使えるか {ConsoleUrl}/settings/workspaces で確かめる。",
            };
        }
        return null;
    }
}
