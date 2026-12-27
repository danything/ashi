using System.Globalization;
using Ashi.Core;
using Ashi.Heads;
using Ashi.Legs;

namespace Ashi;

public static partial class Cli
{
    private static WalkLegs Legs(Store store)
    {
        var cfg = store.Config();
        return new WalkLegs
        {
            Store = store,
            Head = Make.MakeHead(cfg, store.Home),
            Tools = [Tools.FetchUrlTool(cfg), .. Papers.PaperTools(cfg), Archive.ArchiveTool(cfg), .. Tools.NoteTools(store)],
            // ASHI_SEED があれば決まった列のさいころ (新旧の比べ用。無ければいつもの乱数)
            Rng = Core.Rng.FromEnv(),
        };
    }

    /// <summary>Date.toLocaleString() (ja-JP の形)</summary>
    private static string Loc(DateTimeOffset? t) =>
        t is { } v ? Time.Local(v).ToString("yyyy/M/d H:mm:ss", CultureInfo.InvariantCulture) : "Invalid Date";

    public static string Describe(StepOutcome o) => o.Kind switch
    {
        "walked" => $"歩いた({o.Reason switch
        {
            "detour" => "寄り道",
            "echo" => "言い換えの繰り返し",
            "verify" => "言ったことの確かめ",
            "promised" => "次の一歩の約束",
            "observed" => "観測の終わり",
            _ => "点数順",
        }}){(o.NoteId is null ? "前提が変わった問いを直した" : $"ノート {o.NoteId}")}{(o.Profiled ? "・地図を書き直した" : "")}{(o.Reflected ? "・内省した" : "")} → {Loc(o.WakeAt)} まで休む",
        "seeded" => $"{(o.Track == "owner" ? "先回り" : "個性")}の問いを {o.Added} 個探した{(o.Reflected ? "・内省した" : "")} → {Loc(o.WakeAt)} まで休む",
        "asleep" => $"休んでいる({Loc(o.WakeAt)} まで)",
        "broke" => $"{(o.Reason == "steps" ? "今日の歩数の上限に来た" : "今日の予算を使い切った")} → {Loc(o.WakeAt)} まで休む",
        "failed" => $"つまずいた: {o.Error}",
        "core-changed" => "core.md が承認なしに変わっている。確かめて `ashi core --accept` するまで歩かない",
        "paused" => "持ち主が止めている。画面の「いま」から再開するまで歩かない",
        _ => o.Kind,
    };

    private static async partial Task<int> RunMore(string? cmd, Store store, Func<bool> requireInit)
    {
        switch (cmd)
        {
            case "step":
                {
                    if (!requireInit()) return 1;
                    var (walkLock, heldBy) = store.LockWalking();
                    if (walkLock is null)
                    {
                        Console.Error.WriteLine($"pid {heldBy} が歩いている");
                        return 1;
                    }
                    try
                    {
                        store.UpdateWalk(ww => ww with { SleepingUntil = null });
                        Console.WriteLine(Describe(await Walking.Step(Legs(store))));
                    }
                    finally
                    {
                        walkLock.Release();
                        ClaudeCodeHead.StopAllClaudeCode();
                    }
                    return 0;
                }
            case "walk":
                {
                    if (!requireInit()) return 1;
                    var (walkLock, heldBy) = store.LockWalking();
                    if (walkLock is null)
                    {
                        Console.Error.WriteLine($"pid {heldBy} が歩いている");
                        return 1;
                    }
                    using var cts = new CancellationTokenSource();
                    Console.CancelKeyPress += (_, e) =>
                    {
                        Console.WriteLine("止める");
                        e.Cancel = true;
                        cts.Cancel();
                    };
                    try
                    {
                        await new Walker(Legs(store), o => Console.WriteLine($"{Loc(Time.Now())} {Describe(o)}")).Run(cts.Token);
                    }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
                    finally
                    {
                        walkLock.Release();
                        ClaudeCodeHead.StopAllClaudeCode();
                    }
                    return 0;
                }
            // Claude Code の頭に足の道具を出す MCP サーバー (stdio)。頭の側 (Heads.Make.McpServer) が起動する
            case "mcp":
                return await Mcp.Run(store.Home);
            default:
                Console.WriteLine("ashi init | step | walk | status | reset | core [--accept]");
                return 0;
        }
    }
}
