using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ashi.Heads;

// Claude の Messages API を SDK を使わずに叩く (C# の SDK は AOT で動かない)。
// 形は aizuchi の Aizuchi.Claude (ClaudeProvider・SseParser・BlockBuilder) に揃えてある。
// ブロックは JsonObject のまま組み立てる: 受け取ったものをそのまま次の要求に返せるように
// (TS の SDK の finalMessage と同じで、知らないブロック・項目も落とさない)。

/// <summary>Claude API が 2xx 以外を返した (または流れの途中で error が来た)。Message は TS の SDK と同じ「状態 本文」</summary>
public sealed class ClaudeApiException(int status, string body, bool? shouldRetry = null, TimeSpan? retryAfter = null)
    : Exception(status == 0 ? body : $"{status} {(string.IsNullOrEmpty(body) ? "status code (no body)" : body)}")
{
    /// <summary>HTTP の状態。流れの途中の error は種類から当てる (overloaded_error → 529、api_error → 500、ほかは 0)</summary>
    public int Status { get; } = status;
    public string Body { get; } = body;
    /// <summary>x-should-retry の答え (無ければ null)</summary>
    public bool? ShouldRetry { get; } = shouldRetry;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>
/// Server-Sent Events を行単位で食わせ、イベントが閉じた (空行) 時点で data を返す。
/// event: 行は Claude の data にも type が入っているので読まない (aizuchi と同じ)。
/// </summary>
public sealed class SseParser
{
    private readonly StringBuilder _data = new();
    private bool _hasData;

    /// <returns>イベントが完結したらその data。まだなら null</returns>
    public string? Feed(string line)
    {
        if (line.Length == 0)
        {
            if (!_hasData) return null;
            var data = _data.ToString();
            _data.Clear();
            _hasData = false;
            return data;
        }
        if (line[0] == ':') return null; // コメント (keep-alive)
        if (!line.StartsWith("data:", StringComparison.Ordinal)) return null;

        var value = line.AsSpan(5);
        if (value.Length > 0 && value[0] == ' ') value = value[1..];
        if (_hasData) _data.Append('\n');
        _data.Append(value);
        _hasData = true;
        return null;
    }

    /// <summary>流れが終わったときに残っている data (最後に空行が無かったとき)</summary>
    public string? Flush() => Feed("");
}

/// <summary>1 回の応答 (BetaMessage の要るところ)</summary>
public sealed record ClaudeMessage
{
    public string Model { get; init; } = "";
    public string? StopReason { get; init; }
    public JsonObject? StopDetails { get; init; }
    /// <summary>応答のブロック。受け取ったままの形 (次の要求にそのまま返せる)</summary>
    public JsonArray Content { get; init; } = [];
    public JsonObject Usage { get; init; } = [];

    public bool Equals(ClaudeMessage? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

/// <summary>
/// ストリームの断片から応答を組み立てる。content_block_start のブロックを土台に、差分を当てていく。
/// 知らない差分は読まない (ブロックはそのまま残る)
/// </summary>
public sealed class BlockBuilder
{
    private readonly SortedDictionary<int, (JsonObject Block, StringBuilder Json)> _blocks = [];
    private JsonObject _message = [];
    private bool _started;

    public int Count => _blocks.Count;
    public bool Stopped { get; private set; }

    /// <summary>イベント 1 つ (data を読んだもの) を当てる。error のイベントは ClaudeApiException で投げる</summary>
    public void Apply(JsonObject ev)
    {
        switch (Str(ev["type"]))
        {
            case "message_start":
                _message = ev["message"]?.DeepClone() as JsonObject ?? [];
                _started = true;
                break;
            case "content_block_start":
                {
                    var index = Int(ev["index"]) ?? _blocks.Count;
                    var block = ev["content_block"]?.DeepClone() as JsonObject ?? [];
                    _blocks[index] = (block, new StringBuilder());
                    break;
                }
            case "content_block_delta":
                {
                    var index = Int(ev["index"]) ?? _blocks.Count - 1;
                    if (!_blocks.TryGetValue(index, out var p) || ev["delta"] is not JsonObject delta) break;
                    switch (Str(delta["type"]))
                    {
                        case "text_delta": Append(p.Block, "text", Str(delta["text"])); break;
                        case "thinking_delta": Append(p.Block, "thinking", Str(delta["thinking"])); break;
                        case "signature_delta": p.Block["signature"] = Str(delta["signature"]) ?? ""; break;
                        case "input_json_delta": p.Json.Append(Str(delta["partial_json"])); break;
                        case "citations_delta":
                            if (delta["citation"] is { } c)
                            {
                                if (p.Block["citations"] is not JsonArray list) p.Block["citations"] = list = [];
                                list.Add(c.DeepClone());
                            }
                            break;
                    }
                    break;
                }
            case "content_block_stop":
                if (_blocks.TryGetValue(Int(ev["index"]) ?? _blocks.Count - 1, out var done)) FinishInput(done.Block, done.Json);
                break;
            case "message_delta":
                if (ev["delta"] is JsonObject md)
                    foreach (var (k, v) in md.ToList())
                        _message[k] = v?.DeepClone();
                if (ev["usage"] is JsonObject u)
                {
                    if (_message["usage"] is not JsonObject mu) _message["usage"] = mu = [];
                    // 書いてある (null でない) 項目だけ上書きする (SDK と同じ)
                    foreach (var (k, v) in u.ToList())
                        if (v is not null) mu[k] = v.DeepClone();
                }
                break;
            case "message_stop":
                Stopped = true;
                break;
            case "error":
                {
                    var type = Str((ev["error"] as JsonObject)?["type"]);
                    var status = type switch
                    {
                        "overloaded_error" => 529,
                        "api_error" => 500,
                        "rate_limit_error" => 429,
                        _ => 0,
                    };
                    throw new ClaudeApiException(status, ev.ToJsonString());
                }
        }
    }

    /// <summary>組み上がった応答</summary>
    public ClaudeMessage Finish()
    {
        if (!_started) throw new IOException("Claude API の流れに message_start が無い");
        var content = new JsonArray();
        foreach (var (block, json) in _blocks.Values)
        {
            FinishInput(block, json);
            content.Put(block);
        }
        return new ClaudeMessage
        {
            Model = Str(_message["model"]) ?? "",
            StopReason = Str(_message["stop_reason"]),
            StopDetails = _message["stop_details"]?.DeepClone() as JsonObject,
            Content = content,
            Usage = _message["usage"]?.DeepClone() as JsonObject ?? [],
        };
    }

    private static void FinishInput(JsonObject block, StringBuilder json)
    {
        if (json.Length == 0) return;
        block["input"] = JsonNode.Parse(json.ToString());
        json.Clear();
    }

    private static void Append(JsonObject block, string key, string? text) =>
        block[key] = (Str(block[key]) ?? "") + text;

    internal static string? Str(JsonNode? v) =>
        v is JsonValue jv && jv.GetValueKind() == JsonValueKind.String ? jv.GetValue<string>() : null;

    internal static int? Int(JsonNode? v) =>
        v is JsonValue jv && jv.GetValueKind() == JsonValueKind.Number ? (int)jv.GetValue<double>() : null;

    internal static long Long(JsonNode? v) =>
        v is JsonValue jv && jv.GetValueKind() == JsonValueKind.Number ? (long)jv.GetValue<double>() : 0;
}

/// <summary>
/// POST /v1/messages をストリーミングで 1 回呼ぶ。接続の失敗・408/409/429/5xx (529 を含む) は、
/// TS の SDK と同じく 2 回までやり直す (retry-after があれば従い、無ければ 0.5 秒から倍に、8 秒まで)
/// </summary>
public sealed class ClaudeClient(HttpClient http, Func<string, string?> env, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    /// <summary>TS の SDK (@anthropic-ai/sdk 1.x) が送る版</summary>
    public const string ApiVersion = "2026-10-21";

    /// <summary>流れの本文で、何も届かない間の上限 (TS の SDK の既定の時間切れ 10 分と同じ長さ)</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(10);

    public const int MaxRetries = 2;

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task<ClaudeMessage> Stream(JsonObject body, IReadOnlyList<string> betas, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await StreamOnce(body, betas, ct);
            }
            catch (Exception e) when (attempt < MaxRetries && Retryable(e, ct))
            {
                await _delay(RetryDelay(e, attempt), ct);
            }
        }
    }

    private static bool Retryable(Exception e, CancellationToken ct) => e switch
    {
        ClaudeApiException api => api.ShouldRetry ?? api.Status is 408 or 409 or 429 or >= 500,
        HttpRequestException => true,
        IOException => true,
        // HttpClient の時間切れ (呼んだ側が止めたのではない)
        OperationCanceledException => !ct.IsCancellationRequested,
        _ => false,
    };

    private static TimeSpan RetryDelay(Exception e, int attempt)
    {
        if (e is ClaudeApiException { RetryAfter: { } after } && after > TimeSpan.Zero && after < TimeSpan.FromSeconds(60)) return after;
        var seconds = Math.Min(0.5 * Math.Pow(2, attempt), 8);
        // 歩みのさいころ (rng) はここでは振らない (振る回数が TS とずれる)
        return TimeSpan.FromSeconds(seconds * (1 - Random.Shared.NextDouble() * 0.25));
    }

    private async Task<ClaudeMessage> StreamOnce(JsonObject body, IReadOnlyList<string> betas, CancellationToken ct)
    {
        var baseUrl = env("ANTHROPIC_BASE_URL") is { Length: > 0 } b ? b : "https://api.anthropic.com";
        // 鍵は ANTHROPIC_API_KEY (無ければ ANTHROPIC_AUTH_TOKEN)。SDK の 1.x と同じく Bearer で送る
        var key = env("ANTHROPIC_API_KEY") is { Length: > 0 } k ? k
            : env("ANTHROPIC_AUTH_TOKEN") is { Length: > 0 } t ? t
            : throw new InvalidOperationException("Claude API の鍵が無い (ANTHROPIC_API_KEY)");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl.TrimEnd('/')}/v1/messages")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        req.Headers.Add("anthropic-version", ApiVersion);
        if (betas.Count > 0) req.Headers.Add("anthropic-beta", string.Join(",", betas));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            throw new ClaudeApiException((int)res.StatusCode, text, ShouldRetry(res), RetryAfter(res));
        }

        // 本文を読み始めると HttpClient.Timeout は効かない。何も届かない間が IdleTimeout (10 分、TS の SDK の
        // 既定の時間切れと同じ長さ) 続いたら切る。行が届くたびに延ばす (ping も届くので、考えている間は切れない)
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(IdleTimeout);
        await using var stream = await res.Content.ReadAsStreamAsync(idle.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var parser = new SseParser();
        var builder = new BlockBuilder();
        while (true)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(idle.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new IOException($"Claude API の流れが {IdleTimeout.TotalMinutes} 分途切れた");
            }
            if (line is null) break;
            idle.CancelAfter(IdleTimeout);
            if (parser.Feed(line) is { } data) Feed(builder, data);
            if (builder.Stopped) break;
        }
        if (!builder.Stopped && parser.Flush() is { } rest) Feed(builder, rest);
        if (!builder.Stopped) throw new IOException("Claude API の流れが途中で切れた");
        return builder.Finish();
    }

    private static void Feed(BlockBuilder builder, string data)
    {
        if (JsonNode.Parse(data) is JsonObject ev) builder.Apply(ev);
    }

    private static bool? ShouldRetry(HttpResponseMessage res) =>
        res.Headers.TryGetValues("x-should-retry", out var v)
            ? v.FirstOrDefault() switch { "true" => true, "false" => false, _ => null }
            : null;

    private static TimeSpan? RetryAfter(HttpResponseMessage res)
    {
        if (res.Headers.TryGetValues("retry-after-ms", out var ms)
            && double.TryParse(ms.FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var m))
            return TimeSpan.FromMilliseconds(m);
        if (res.Headers.RetryAfter is { } ra)
        {
            if (ra.Delta is { } d) return d;
            if (ra.Date is { } date) return date - DateTimeOffset.UtcNow;
        }
        return null;
    }

    /// <summary>既定の HttpClient (1 回の要求は 10 分まで。SDK の既定と同じ)</summary>
    public static readonly HttpClient DefaultHttp = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromMinutes(10),
    };
}

internal static class JsonArrayExtensions
{
    /// <summary>JsonArray.Add の JsonNode を取る方 (Add&lt;T&gt; は AOT で使えない)</summary>
    public static void Put(this JsonArray a, JsonNode? node) => a.Add(node);
}
