using System.Globalization;
using Ashi.Core;

namespace Ashi;

/// <summary>
/// 手元で動かすための入口 (cli.ts)。画面付きで常駐させるときはサーバーが歩くので、これは使わない。
///
///   ashi init [問い...]   状態ディレクトリを作る (問いを渡すと最初の行き先になる)
///   ashi step             1 歩だけ歩く (休み中でも起こす)
///   ashi walk             止めるまで歩く (Ctrl+C)
///   ashi status           いまの様子
///   ashi reset            学びを白紙に戻す (archive/ へ移す。歩いているプロセスがあれば画面から)
///   ashi core --accept    core.md の書き換えを認める (人だけが実行する)
///
/// 状態ディレクトリは --home か ASHI_HOME、無ければ ./data
/// </summary>
public static partial class Cli
{
    public static async Task<int> Run(string[] args)
    {
        string? home = null;
        var accept = false;
        var positionals = new List<string>();
        foreach (var a in args)
        {
            if (a.StartsWith("--home=", StringComparison.Ordinal)) home = a["--home=".Length..];
            else if (a == "--accept") accept = true;
            else positionals.Add(a);
        }
        // --home <dir> の形も受ける
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i] == "--home")
            {
                home = args[i + 1];
                positionals.Remove(args[i]);
                positionals.Remove(args[i + 1]);
            }
        var cmd = positionals.FirstOrDefault();
        var rest = positionals.Skip(1).ToList();
        var store = new Store(Path.GetFullPath(home ?? (Environment.GetEnvironmentVariable("ASHI_HOME") is { Length: > 0 } h ? h : "data")));

        bool RequireInit()
        {
            if (store.Exists()) return true;
            Console.Error.WriteLine($"{store.Home} はまだ無い。先に ashi init");
            return false;
        }

        switch (cmd)
        {
            case "init":
                store.Init(rest);
                Console.WriteLine($"{store.Home} を作った。core.md と設定(ashi.json、画面の「設定」でも変えられる)を確かめてから歩かせる");
                return 0;
            case "status":
                {
                    if (!RequireInit()) return 1;
                    var w = store.Walk();
                    var b = store.Budget(Time.LocalDay(Time.Now()));
                    var cfg = store.Config();
                    var qs = store.Questions();
                    Console.WriteLine($"歩数 {w.Steps} / ノート {store.Notes().Count} / 開いている問い {qs.Count(q => q.Status == "open")}");
                    Console.WriteLine($"今日 ${b.SpentUsd.ToString("F3", CultureInfo.InvariantCulture)} / ${cfg.Budget.DailyUsd.ToString(CultureInfo.InvariantCulture)}");
                    Console.WriteLine(w.SleepingUntil is { } until && Time.Parse(until) is { } t
                        ? $"{Time.Local(t).ToString("yyyy/M/d H:mm:ss", CultureInfo.InvariantCulture)} まで休む"
                        : "起きている");
                    if (Store.HashText(store.Core()) != w.CoreHash) Console.WriteLine("core.md が承認なしに変わっている(ashi core --accept)");
                    return 0;
                }
            case "reset":
                {
                    if (!RequireInit()) return 1;
                    var (walkLock, heldBy) = store.LockWalking();
                    if (walkLock is null)
                    {
                        Console.Error.WriteLine($"pid {heldBy} が歩いている。画面の「頭の中」からリセットする");
                        return 1;
                    }
                    try
                    {
                        Console.WriteLine($"学びを白紙に戻した。前の学びは {store.ResetLearning(Time.Now())} にある");
                    }
                    finally { walkLock.Release(); }
                    return 0;
                }
            case "core":
                {
                    if (!RequireInit()) return 1;
                    if (!accept)
                    {
                        Console.Write(store.Core());
                        Console.WriteLine();
                        return 0;
                    }
                    var w = store.Walk();
                    w.CoreHash = Store.HashText(store.Core());
                    store.SaveWalk(w);
                    store.Log("core-accepted");
                    Console.WriteLine("core.md の今の中身を認めた");
                    return 0;
                }
            default:
                return await RunMore(cmd, store, RequireInit);
        }
    }

    /// <summary>歩み (step / walk) と MCP。ループを移す段で足す</summary>
    private static partial Task<int> RunMore(string? cmd, Store store, Func<bool> requireInit);
}
