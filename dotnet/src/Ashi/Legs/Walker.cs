using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>止められるまで歩き続ける。休んでいる間は眠る。Wake() で早く起こせる (legs/walk.ts の Walker)</summary>
public sealed class Walker(WalkLegs legs, Action<StepOutcome>? onStep = null)
{
    private TaskCompletionSource? _wakeEarly;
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
                catch (Exception e)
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
        var w = legs.Store.Walk();
        legs.Store.SaveWalk(w with { SleepingUntil = null });
        _wakeEarly?.TrySetResult();
    }

    private async Task Sleep(double ms, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _wakeEarly = tcs;
        using var reg = ct.Register(() => tcs.TrySetResult());
        using var delay = new CancellationTokenSource();
        // Task.Delay の上限 (約 24.8 日) を超えないように
        var timer = Task.Delay(TimeSpan.FromMilliseconds(Math.Min(ms, int.MaxValue)), delay.Token);
        await Task.WhenAny(tcs.Task, timer);
        await delay.CancelAsync();
        _wakeEarly = null;
    }
}
