using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Ashi.Core;

// 頭 (LLM) とのつなぎ目。足 (Ashi 本体) は頭をこの形でしか知らない (head/head.ts)。
// 頭を差し替えるときは IHead を実装した別のクラスを作り、HeadFactory で渡すものを変えるだけにする。

/// <summary>頭が使える道具。実行するのは足で、読み取り専用のものしか渡さない (legs/tools.ts)</summary>
public sealed class Tool
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required JsonObject InputSchema { get; init; }
    /// <summary>足が中身を見て、書き込みや外への副作用が無いと確かめた印 (いつも true)</summary>
    public bool ReadOnly => true;
    /// <summary>入力は頭が書いた JSON。失敗は例外で返す (頭には is_error の結果として渡る)</summary>
    public required Func<JsonElement, CancellationToken, Task<string>> Run { get; init; }
}

/// <summary>ここまでのやり取りの 1 つ。role は user / assistant</summary>
public sealed record Turn(string Role, string Text);

/// <summary>
/// 使った量。costUsd は頭の側が知っている料金で見積もった額 (ドル)。
/// cache の 2 つと byTask は、どちらかの側にあるときだけ持つ (無ければ null で、書かない)
/// </summary>
public sealed record Usage
{
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public double CostUsd { get; set; }
    public long? CacheReadTokens { get; set; }
    public long? CacheWriteTokens { get; set; }
    public Dictionary<string, TaskUsage>? ByTask { get; set; }

    public static Usage None() => new();

    /// <summary>1 回の呼び出しの使用量に、仕事の内訳を付ける (taskUsage)</summary>
    public static Usage ForTask(string task, Usage u) => u with
    {
        ByTask = new()
        {
            [task] = new TaskUsage
            {
                Calls = 1,
                InputTokens = u.InputTokens,
                OutputTokens = u.OutputTokens,
                CacheReadTokens = u.CacheReadTokens ?? 0,
            },
        },
    };

    /// <summary>addUsage</summary>
    public static Usage Add(Usage a, Usage b)
    {
        var output = new Usage
        {
            InputTokens = a.InputTokens + b.InputTokens,
            OutputTokens = a.OutputTokens + b.OutputTokens,
            CostUsd = a.CostUsd + b.CostUsd,
        };
        if (a.CacheReadTokens is not null || b.CacheReadTokens is not null)
            output.CacheReadTokens = (a.CacheReadTokens ?? 0) + (b.CacheReadTokens ?? 0);
        if (a.CacheWriteTokens is not null || b.CacheWriteTokens is not null)
            output.CacheWriteTokens = (a.CacheWriteTokens ?? 0) + (b.CacheWriteTokens ?? 0);
        output.ByTask = AddByTask(a.ByTask, b.ByTask);
        return output;
    }

    private static Dictionary<string, TaskUsage>? AddByTask(Dictionary<string, TaskUsage>? a, Dictionary<string, TaskUsage>? b)
    {
        if (a is null) return b;
        if (b is null) return a;
        var output = new Dictionary<string, TaskUsage>(a);
        foreach (var (k, v) in b)
        {
            output[k] = output.TryGetValue(k, out var w)
                ? new TaskUsage
                {
                    Calls = w.Calls + v.Calls,
                    InputTokens = w.InputTokens + v.InputTokens,
                    OutputTokens = w.OutputTokens + v.OutputTokens,
                    CacheReadTokens = w.CacheReadTokens + v.CacheReadTokens,
                }
                : v;
        }
        return output;
    }
}

public sealed record ThinkRequest
{
    /// <summary>ログと料金の内訳に出す名前 (explore / reflect など)</summary>
    public required string Task { get; init; }
    public required string System { get; init; }
    /// <summary>ここまでのやり取り (人との対話)。古い順。最後の問いかけは Prompt に置く</summary>
    public IReadOnlyList<Turn>? History { get; init; }
    public required string Prompt { get; init; }
    /// <summary>答えの形。頭はこの JSON だけを返す</summary>
    public required JsonObject Schema { get; init; }
    public IReadOnlyList<Tool>? Tools { get; init; }
    /// <summary>道具を使う往復の上限。超えたら道具を取り上げて答えを出させる</summary>
    public int? MaxToolRounds { get; init; }
    /// <summary>この 1 回で使ってよい額 (ドル)。超えそうなら道具を取り上げて答えを出させる</summary>
    public double? MaxCostUsd { get; init; }
    /// <summary>頭の側が持っている調べ物の手段 (Claude ならサーバー側の web 検索) を使ってよいか</summary>
    public bool AllowWeb { get; init; }
}

public sealed record ThinkResult<T>(T Output, Usage Usage);

public interface IHead
{
    /// <summary>名前 (ログ用。モデル名など)</summary>
    string Name { get; }

    /// <summary>頭が返した答え (JSON) をそのまま返す。型にするのは <see cref="HeadExtensions.Think{T}"/></summary>
    Task<ThinkResult<JsonNode>> ThinkJson(ThinkRequest req, CancellationToken ct = default);
}

public static class HeadExtensions
{
    /// <summary>
    /// 頭に考えさせ、答えを T にする。形が合わなければ HeadException (TS の `as T` は確かめないが、
    /// こちらは型が要るので、読めなければ答えが JSON でなかったのと同じに扱う)
    /// </summary>
    public static async Task<ThinkResult<T>> Think<T>(this IHead head, ThinkRequest req, JsonTypeInfo<T> type, CancellationToken ct = default)
    {
        var r = await head.ThinkJson(req, ct);
        try
        {
            var output = r.Output.Deserialize(type);
            if (output is null) throw new HeadException("答えが空", r.Usage);
            return new ThinkResult<T>(output, r.Usage);
        }
        catch (JsonException e)
        {
            throw new HeadException($"答えの形が違う: {e.Message}", r.Usage);
        }
    }
}

/// <summary>頭が答えを返せなかった (拒否・形が違う・上限切れ)。足はこの 1 歩を捨てて休む</summary>
public class HeadException(string message, Usage usage) : Exception(message)
{
    public Usage Usage { get; } = usage;
}

/// <summary>
/// 弾かれたことの知らせ。権限・鍵・課金が足りず、人が手を打たないと進めないもの。
/// 足はこれを持ち主に見せ、同じ key が初めて出たときに通知する (legs/blockers.ts)
/// </summary>
public sealed record Blockage
{
    /// <summary>同じ原因をまとめる鍵 (head:auth・feed:blog・fetch:example.com など)</summary>
    public required string Key { get; init; }
    public required string Title { get; init; }
    /// <summary>権限の付け方・直し方 (Markdown)</summary>
    public required string Remedy { get; init; }
    public string? Detail { get; init; }
}

/// <summary>頭の側で弾かれた (鍵が無い・課金・機能が無効)。HeadException と同じく使った分を持つ</summary>
public sealed class HeadAccessException(string message, Usage usage, Blockage blockage) : HeadException(message, usage)
{
    public Blockage Blockage { get; } = blockage;
}

/// <summary>頭の答え (snake_case の項目名をそのまま持つ型) の読み書き。答えの型はここに足す</summary>
[JsonSourceGenerationOptions(
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(JsonNode))]
public sealed partial class HeadJson : JsonSerializerContext;
