using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi;

/// <summary>resetLearning の結果 (ok なら archive、だめなら message)</summary>
public sealed record ResetResult(bool Ok, string? Archive, string? Message);

/// <summary>
/// 仮のもの (lib/server/runtime.ts。取りまとめ役が walk と一緒に移す)。画面が呼ぶ名前だけを揃えてある。
/// 歩み (Walker) が無いので、状態ファイルだけで済むもの (止める・起こす・リセット・設定の保存) は
/// runtime.ts の「歩いていないプロセス」と同じ振る舞いにしてある (画面の E2E を回すため)。頭・道具・X は投げる
/// </summary>
public sealed class Runtime(Store store)
{
    public bool IsWalking() => false;

    public bool IsStepping() => false;

    public bool IsPaused() => store.Walk().Paused is not null;

    /// <summary>休みを切り上げさせる。歩いていないプロセスでは sleepingUntil を消すだけ</summary>
    public void WakeNow() => store.SaveWalk(store.Walk() with { SleepingUntil = null });

    public void SetPaused(bool on, string by)
    {
        var w = store.Walk();
        if (on)
        {
            store.SaveWalk(w with { Paused = new Paused { At = Time.Iso(Time.Now()), By = by } });
            store.Log("paused", new JsonObject { ["by"] = by });
        }
        else
        {
            store.SaveWalk(w with { Paused = null });
            store.Log("resumed", new JsonObject { ["by"] = by });
            WakeNow();
        }
    }

    public ResetResult ResetLearning()
    {
        if (IsStepping()) return new(false, null, "いま歩いている途中です。休みに入ってからもう一度押してください");
        var archive = store.ResetLearning(Time.Now());
        WakeNow();
        return new(true, archive, null);
    }

    /// <summary>画面で設定を変えた。何を変えたかだけを残す</summary>
    public void SaveConfig(Config cfg, string by)
    {
        var before = Json.Node(store.Config(), StateJson.Default.Config) as JsonObject ?? [];
        store.SaveConfig(cfg);
        var after = Json.Node(store.Config(), StateJson.Default.Config) as JsonObject ?? [];
        var changed = new JsonArray();
        foreach (var (k, v) in after)
            if (Json.Stringify(before[k]) != Json.Stringify(v)) changed.Add((JsonNode?)JsonValue.Create(k));
        store.Log("settings", new JsonObject { ["by"] = by, ["changed"] = changed });
    }

    public IHead GetHead() => throw new NotImplementedException("runtime 待ち");

    public List<Tool> GetTools() => throw new NotImplementedException("runtime 待ち");

    public void KickCleanup() => throw new NotImplementedException("runtime 待ち");
}
