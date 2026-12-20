using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>止められるまで歩き続ける。休んでいる間は眠る。Wake() で早く起こせる (legs/walk.ts の Walker)</summary>
public sealed class Walker(WalkLegs legs, Action<StepOutcome>? onStep = null)
{
    private TaskCompletionSource? _wakeEarly;
    // 起こされた印。1 歩の途中 (Sleep が _wakeEarly を置く前) に来た Wake も取りこぼさないよう、先に立てて Sleep の前に見る
    private int _wakeRequested;
    private volatile bool _running;
    private volatile bool _stepping;

    public bool Running => _running;

    /// <summary>いま 1 歩の途中か (頭を待っている間など)。学びのリセットはこの間はしない</summary>
    public bool Stepping => _stepping;

    public async Task Run(CancellationToken ct = default)
    {
        _running = true;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                StepOutcome o;
                _stepping = true;
                try
                {
                    o = await Walking.Step(legs, ct);
                }
                // 止められたときは何も書かずに抜ける (終わる途中で、錠を外した後に書かないため)
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    // 状態ファイルが読めない等。1 歩を落としても歩き続ける
                    legs.Store.Log("crashed", new JsonObject { ["error"] = e.Message });
                    o = new StepOutcome { Kind = "failed", Error = $"Error: {e.Message}", WakeAt = Time.Now().AddMinutes(1) };
                }
                finally
                {
                    _stepping = false;
                }
                onStep?.Invoke(o);
                if (o.Kind == "core-changed" || o.WakeAt is not { } wakeAt) return;
                var ms = Time.Ms(wakeAt) - Time.Ms(legs.Now?.Invoke() ?? Time.Now());
                if (ms > 0) await Sleep(ms, ct);
            }
        }
        finally
        {
            _running = false;
        }
    }

    /// <summary>休みを切り上げて、すぐ次の 1 歩へ</summary>
    public void Wake()
    {
        legs.Store.UpdateWalk(w => w with { SleepingUntil = null });
        Volatile.Write(ref _wakeRequested, 1);
        _wakeEarly?.TrySetResult();
    }

    private async Task Sleep(double ms, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _wakeEarly = tcs;
        // 置く前に来た Wake
        if (Interlocked.Exchange(ref _wakeRequested, 0) == 1)
        {
            _wakeEarly = null;
            return;
        }
        using var reg = ct.Register(() => tcs.TrySetResult());
        using var delay = new CancellationTokenSource();
        // Task.Delay の上限 (約 24.8 日) を超えないように
        var timer = Task.Delay(TimeSpan.FromMilliseconds(Math.Min(ms, int.MaxValue)), delay.Token);
        await Task.WhenAny(tcs.Task, timer);
        await delay.CancelAsync();
        _wakeEarly = null;
        Interlocked.Exchange(ref _wakeRequested, 0);
    }
}
