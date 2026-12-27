using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Heads;
using Ashi.Legs;

namespace Ashi;

/// <summary>
/// 画面のサーバーと歩みを 1 つのプロセスにまとめる (状態ファイルを 2 つのプロセスで書き合わないため)。
/// ASHI_WALK=0 なら歩かせず、画面だけ出す (runtime.ts)
/// </summary>
public sealed class Runtime(Store store, Func<string, string?>? env = null)
{
    private readonly Func<string, string?> _env = env ?? Environment.GetEnvironmentVariable;
    private readonly Lock _gate = new();
    private (string Key, IHead Head)? _head;
    private (string Key, IHead Head)? _stranger;
    private Walker? _walker;
    private Store.WalkLock? _lock;
    private readonly CancellationTokenSource _stop = new();
    private Task? _walking;

    public Store Store { get; } = store;

    /// <summary>頭。繋ぎ方・モデル・effort は設定から。画面で変えたら、次に呼ぶときに作り直す</summary>
    public IHead GetHead()
    {
        var cfg = Store.Config();
        var key = $"{cfg.Head}:{cfg.Model}:{cfg.Effort}";
        lock (_gate)
        {
            if (_head?.Key != key) _head = (key, Make.MakeHead(cfg, Store.Home));
            return _head.Value.Head;
        }
    }

    /// <summary>よそ者の話し相手。頭と同じ繋ぎ方で、モデルだけ設定の stranger.model にする</summary>
    public IHead? GetStranger()
    {
        var cfg = Store.Config();
        if (!cfg.Stranger.Enabled) return null;
        var key = $"{cfg.Head}:{cfg.Stranger.Model}:{cfg.Effort}";
        lock (_gate)
        {
            if (_stranger?.Key != key) _stranger = (key, Make.MakeHead(cfg with { Model = cfg.Stranger.Model }, Store.Home));
            return _stranger.Value.Head;
        }
    }

    /// <summary>
    /// 呼ぶたびに今の設定の頭へ取り次ぐ頭。歩みは起動時に受け取った頭を持ち続けるので、画面で
    /// モデルや effort を変えても効くように、これを渡す
    /// </summary>
    private sealed class LiveHead(Func<IHead?> get) : IHead
    {
        public string Name => get()?.Name ?? "(無し)";

        public Task<ThinkResult<JsonNode>> ThinkJson(ThinkRequest req, CancellationToken ct = default) =>
            (get() ?? throw new InvalidOperationException("頭が無い(よそ者との対話を止めている)")).ThinkJson(req, ct);
    }

    /// <summary>
    /// 画面で設定を変えた。X を止めたらストリームも切る (開いたままだと、届いたイベントを読むたびに
    /// 料金がかかる)。頭は次に呼ぶときに作り直される
    /// </summary>
    public void SaveConfig(Config cfg, string by)
    {
        var before = Json.Node(Store.Config(), Json.Line.Config) as JsonObject ?? [];
        Store.SaveConfig(cfg);
        var afterCfg = Store.Config();
        var after = Json.Node(afterCfg, Json.Line.Config) as JsonObject ?? [];
        // 何を変えたかだけを残す
        var changed = after.Where(kv => Json.Stringify(before[kv.Key]) != Json.Stringify(kv.Value)).Select(kv => kv.Key);
        var log = new JsonObject { ["by"] = by, ["changed"] = Js.JArr(changed) };
        // モデルが変わると個性の数字の前後を比べられなくなるので、いつ何から何に替えたかも残す
        void Swap(string key, JsonNode? from, string to)
        {
            if (Js.Str(from) != to) log[key] = new JsonObject { ["from"] = from?.DeepClone(), ["to"] = to };
        }
        Swap("model", before["model"], afterCfg.Model);
        Swap("strangerModel", before["stranger"]?["model"], afterCfg.Stranger.Model);
        Store.Log("settings", log);
        if (!afterCfg.X.Enabled) CancelStream();
    }

    public List<Tool> GetTools()
    {
        // 頭の fetch_url が弾かれたら持ち主に知らせ、同じ先が通ったら片づける
        var watch = new FetchWatch
        {
            Blocked = (host, status) =>
            {
                var b = status is { } s ? Blockers.FetchBlockage(host, s) : Blockers.FetchBlockage(host, "private");
                if (b is not null) _ = Blockers.RaiseBlocker(Store, "fetch", b, Time.Now());
            },
            Ok = host => Blockers.ResolveBlockers(Store, $"fetch:{host}", Time.Now()),
            Denied = (host, status) => Store.Log("fetch-denied", new JsonObject { ["host"] = host, ["status"] = status }),
        };
        var cfg = Store.Config();
        return
        [
            Tools.FetchUrlTool(cfg, new GetDeps(), watch),
            .. Papers.PaperTools(cfg),
            Archive.ArchiveTool(cfg, new GetDeps(), host => Blockers.ResolveBlockers(Store, $"fetch:{host}", Time.Now())),
            .. Tools.NoteTools(Store),
        ];
    }

    public void StartWalking()
    {
        if (_walker is not null || _env("ASHI_WALK") == "0") return;
        var (walkLock, heldBy) = Store.LockWalking();
        if (walkLock is null)
        {
            Console.Error.WriteLine($"[ashi] pid {heldBy} が歩いているので、このプロセスは画面だけ出す");
            return;
        }
        _lock = walkLock;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => walkLock.Release();
        _walker = new Walker(
            new WalkLegs
            {
                Store = Store,
                Head = new LiveHead(GetHead),
                Tools = GetTools(),
                Stranger = new LiveHead(GetStranger),
                Rng = Core.Rng.FromEnv(_env),
            },
            o => Console.WriteLine($"[ashi] {o.Kind}{(o.WakeAt is { } w ? $" → {Time.Iso(w)}" : "")}"));
        _walking = Task.Run(() => _walker.Run(_stop.Token));
        StartCleanupTimer();
        StartNewsTimer();
        StartMentions(_stop.Token);
    }

    /// <summary>
    /// サーバーの終わり。歩みの休み (タイマー) と頭の CLI が残っているとプロセスが終わらず、Pod が
    /// terminationGracePeriodSeconds (30 秒) いっぱい待って殺される。歩みの途中で止めても、状態ファイルは
    /// 差し替えで書くので壊れない (その 1 歩が無かったことになるだけ)
    /// </summary>
    public void Shutdown()
    {
        _stop.Cancel();
        ClaudeCodeHead.StopAllClaudeCode();
        // 1 歩の後始末 (使った分の Charge) を終えてから錠を外す。待つのは少しだけ (Pod の猶予は 30 秒)
        try { _walking?.Wait(TimeSpan.FromSeconds(10)); }
        catch (AggregateException) { }
        _lock?.Release();
    }

    public bool IsWalking() => _walker?.Running == true;

    /// <summary>休みを切り上げさせる。歩いていないプロセスでは sleepingUntil を消すだけ</summary>
    public void WakeNow()
    {
        if (_walker is not null) _walker.Wake();
        else Store.UpdateWalk(ww => ww with { SleepingUntil = null });
    }

    /// <summary>学びを白紙に戻す (archive へ移す)。1 歩の途中なら断る。戻したらすぐ歩き出させる</summary>
    public (bool Ok, string Message) ResetLearning()
    {
        if (_walker?.Stepping == true) return (false, "いま歩いている途中です。休みに入ってからもう一度押してください");
        var archive = Store.ResetLearning(Time.Now());
        WakeNow();
        return (true, archive);
    }

    public bool IsStepping() => _walker?.Stepping == true;

    /// <summary>持ち主が止めているか</summary>
    public bool IsPaused() => Store.Walk().Paused is not null;

    /// <summary>
    /// 止める / 再開する (費用を抑えるため)。止めたら X のストリームも切る (開いたままだと、届いた
    /// メンションを読むたびに料金がかかる)。再開したら歩みをすぐ起こす
    /// </summary>
    public void SetPaused(bool on, string by)
    {
        if (on)
        {
            Store.UpdateWalk(w => w with { Paused = new Paused { At = Time.Iso(Time.Now()), By = by } });
            CancelStream();
            Store.Log("paused", new JsonObject { ["by"] = by });
        }
        else
        {
            Store.UpdateWalk(w => w with { Paused = null });
            Store.Log("resumed", new JsonObject { ["by"] = by });
            WakeNow();
        }
    }

    /// <summary>
    /// X の前の用途の投稿を消す係を 15 分ごとに回す (削除は 15 分に 50 件まで)。
    /// 歩いているプロセスだけで回す (状態ファイルを 2 つのプロセスで書き合わない)
    /// </summary>
    private void StartCleanupTimer()
    {
        async Task Tick()
        {
            if (IsPaused()) return;
            try
            {
                if (await XCleanupLeg.RunCleanup(Store, Time.Now(), _env) is { } r)
                    Console.WriteLine($"[ashi] x-cleanup {r.Deleted} 件消した、残り {r.Left}");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[ashi] x-cleanup {e.Message}");
            }
        }
        var ct = _stop.Token;
        _ = Task.Run(async () =>
        {
            // 起動のたびに間を空けずに回すと上限に当たりやすいので、前回から 15 分空いていれば回す
            var last = Store.XCleanup()?.LastRunAt;
            if (string.IsNullOrEmpty(last) || Time.Ms(Time.Now()) - Time.Ms(last) >= XCleanupLeg.CleanupEveryMs)
            {
                await Delay(10_000, ct);
                if (!ct.IsCancellationRequested) await Tick();
            }
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(XCleanupLeg.CleanupEveryMs));
            while (await WaitTick(timer, ct)) await Tick();
        }, ct);
    }

    /// <summary>画面から受け取った直後に 1 回回す (待たずに始める)</summary>
    public void KickCleanup()
    {
        if (_walker is null || IsPaused()) return;
        _ = Task.Run(async () =>
        {
            try { await XCleanupLeg.RunCleanup(Store, Time.Now(), _env); }
            catch (Exception e) { Console.Error.WriteLine($"[ashi] x-cleanup {e.Message}"); }
        });
    }

    /// <summary>ニュースの見出しを目にしておく。1 時間ごとに見て、読む間隔 (news.everyHours) が来ていれば読む</summary>
    private void StartNewsTimer()
    {
        async Task Tick()
        {
            try
            {
                if (await News.RefreshNews(Store, Time.Now()) is { } r)
                    Console.WriteLine($"[ashi] news {r.Items.Count} 件を覚えている");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[ashi] news {e.Message}");
            }
        }
        var ct = _stop.Token;
        _ = Task.Run(async () =>
        {
            await Delay(15_000, ct);
            if (!ct.IsCancellationRequested) await Tick();
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            while (await WaitTick(timer, ct)) await Tick();
        }, ct);
    }

    private static async Task Delay(int ms, CancellationToken ct)
    {
        try { await Task.Delay(ms, ct); }
        catch (OperationCanceledException) { }
    }

    private static async Task<bool> WaitTick(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }

    // X のメンションに返す係。ストリーム (X Activity API) で届いたらすぐ、届かなくても見に行く方式で拾う。
    // 歩みとは別に回す (歩みの中だと、休んでいる間と間隔の分だけ返事が 1〜2 時間遅れた)
    private volatile bool _streamUp;
    /// <summary>いまのストリームの接続。止めたときに切る</summary>
    private CancellationTokenSource? _streamConn;
    private int _conversing;
    private int _converseScheduled;

    private void CancelStream()
    {
        try { _streamConn?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void ConverseSoon(int delayMs)
    {
        if (Interlocked.Exchange(ref _converseScheduled, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Delay(delayMs, _stop.Token);
            Interlocked.Exchange(ref _converseScheduled, 0);
            // 止めている間は返さない (見に行くのも、返事を考えるのも)
            if (_stop.IsCancellationRequested || IsPaused()) return;
            if (Interlocked.Exchange(ref _conversing, 1) == 1)
            {
                ConverseSoon(30_000);
                return;
            }
            try
            {
                var r = await Converse.CheckMentions(new CheckMentionsContext
                {
                    Store = Store,
                    Head = GetHead(),
                    Env = _env,
                    PollMinutes = _streamUp ? 60 : 5,
                });
                if (r is { Replied.Count: > 0 }) Console.WriteLine($"[ashi] x {r.Replied.Count} 件返した");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[ashi] x-converse {e.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _conversing, 0);
            }
        });
    }

    private void StartMentions(CancellationToken signal)
    {
        // 見に行く方式 (ストリームが落ちている間の保険、返事待ちの取りこぼしも拾う)
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            while (await WaitTick(timer, signal)) ConverseSoon(0);
        }, signal);
        _ = Task.Run(async () =>
        {
            var wait = 5_000;
            while (!signal.IsCancellationRequested)
            {
                await Delay(wait, signal);
                if (signal.IsCancellationRequested) return;
                var cfg = Store.Config();
                if (!cfg.X.Enabled || Store.XAccount() is null || string.IsNullOrEmpty(_env("X_BEARER_TOKEN")))
                {
                    wait = 5 * 60_000;
                    continue;
                }
                // 止めている間はつながない (届いたイベントを読むだけで料金がかかる)
                if (IsPaused())
                {
                    wait = 60_000;
                    continue;
                }
                using var conn = CancellationTokenSource.CreateLinkedTokenSource(signal);
                _streamConn = conn;
                try
                {
                    await XStream.EnsureSubscriptions(Store, Time.Now(), _env);
                    var r = await XStream.ReadStream(
                        line =>
                        {
                            _streamUp = true;
                            // 同じ会話に続けて来ることがあるので、少し待ってまとめて返事を考える
                            if (XStream.AcceptStreamEvent(Store, line, Time.Now())) ConverseSoon(15_000);
                        },
                        conn.Token,
                        _env,
                        null,
                        () =>
                        {
                            // つながったら片づける (切れるまで待たない)
                            _streamUp = true;
                            Blockers.ResolveBlockers(Store, "x:stream", Time.Now());
                            Console.WriteLine("[ashi] x-stream つながった");
                        });
                    if (!r.Ok)
                    {
                        _streamUp = false;
                        await Blockers.RaiseBlocker(Store, "x", new Blockage
                        {
                            Key = "x:stream",
                            Title = "X のメンションをその場で受け取れない(ストリーム)",
                            Detail = $"activity/stream {r.Status}",
                            Remedy = "Infisical の x-bearer-token が、Ashi をつないだ X のアプリ(xool と同じアプリ)の Bearer Token か確かめる(xool の x-bearer-token への参照にする)。それまでは 5 分おきに見に行く。",
                        }, Time.Now());
                        wait = 30 * 60_000;
                        continue;
                    }
                    Blockers.ResolveBlockers(Store, "x:stream", Time.Now());
                    wait = 5_000;
                }
                catch (Exception e)
                {
                    // 止めたので切れた。知らせずに待つ
                    if (IsPaused())
                    {
                        wait = 60_000;
                        continue;
                    }
                    if (signal.IsCancellationRequested) return;
                    var status = e is XException xe ? xe.Status : 0;
                    if (status is 401 or 403)
                    {
                        // 断られたものを毎分叩いても変わらない。知らせて、しばらく置く (見に行く方式が 5 分おきに回る)
                        await Blockers.RaiseBlocker(Store, "x", new Blockage
                        {
                            Key = "x:stream",
                            Title = "X のメンションをその場で受け取れない(X Activity API)",
                            Detail = Js.Slice(e.Message, 0, 300),
                            Remedy = "X の開発者ポータルで、このアプリ(xool と同じアプリ)に X Activity API が使えるか確かめる(プランや申し込みが要ることがある)。使えなくても、5 分おきに見に行く方式で返事はする。",
                        }, Time.Now());
                        wait = 6 * 60 * 60_000;
                    }
                    else
                    {
                        Console.Error.WriteLine($"[ashi] x-stream {e.Message}");
                        wait = 60_000;
                    }
                }
                finally
                {
                    _streamUp = false;
                    _streamConn = null;
                }
            }
        }, signal);
    }
}
