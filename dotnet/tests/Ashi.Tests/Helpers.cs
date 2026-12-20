using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Tests;

/// <summary>テストの下回り (tests/helpers.ts と同じもの)</summary>
internal static class Helpers
{
    /// <summary>まっさらな状態ディレクトリ</summary>
    public static Store FreshStore(params string[] seed)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ashi-test", "home-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        var store = new Store(dir);
        store.Init(seed);
        return store;
    }

    /// <summary>問い (q)。既定の値に over を当てる</summary>
    public static Question Q(Func<Question, Question>? over = null)
    {
        var q = new Question
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Text = "問い",
            Theme = "t",
            Track = "self",
            Interest = 0.5,
            Importance = 0.5,
            Feasibility = 0.5,
            Status = "open",
            Visits = 0,
            CreatedAt = "2026-09-24T00:00:00.000Z",
        };
        return over is null ? q : over(q);
    }

    /// <summary>歩みの答え (explore)。over の項目で上書きする</summary>
    public static JsonObject Explore(JsonObject? over = null)
    {
        var o = new JsonObject
        {
            ["title"] = "ノートの題",
            ["summary"] = "要約",
            // 書き損じ (blankNote) に当たらない長さにしておく
            ["findings"] = "本文。調べた結果を書いたノートの中身で、書き損じとみなされない程度の長さの文章を置いておく。",
            ["answered"] = false,
            ["new_questions"] = new JsonArray(),
            ["tiredness"] = 0.2,
            ["sleep_minutes"] = 30,
        };
        if (over is not null)
            foreach (var (k, v) in over.ToList()) o[k] = v?.DeepClone();
        return o;
    }
}

/// <summary>仕事 (task) ごとに決めた答えを返す頭。受け取った頼みを全部取っておく</summary>
internal sealed class FakeHead(Dictionary<string, Func<ThinkRequest, JsonNode>> replies) : IHead
{
    public string Name => "fake";
    public List<ThinkRequest> Calls { get; } = [];
    public double CostUsd { get; set; } = 0.01;

    public Task<ThinkResult<JsonNode>> ThinkJson(ThinkRequest req, CancellationToken ct = default)
    {
        Calls.Add(req);
        var usage = new Usage { InputTokens = 100, OutputTokens = 50, CostUsd = CostUsd };
        if (!replies.TryGetValue(req.Task, out var reply))
            throw new HeadException($"{req.Task} の答えを用意していない", usage);
        return Task.FromResult(new ThinkResult<JsonNode>(reply(req), usage));
    }
}
