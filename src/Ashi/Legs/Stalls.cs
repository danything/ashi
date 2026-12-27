using Ashi.Core;

namespace Ashi.Legs;

/// <summary>道具の不調で空振りした歩み (Ashi の改善案、2026-12-27)</summary>
public static class Stalls
{
    /// <summary>1 本の問いで、約束の先回しを取っておく回数の上限</summary>
    public const int Max = 2;

    /// <summary>道具が戻るのを待つ時間</summary>
    public const int RetryHours = 6;

    /// <summary>道具を包み、相手の応答なし・429・5xx を数える。頭に渡る結果は変えない</summary>
    public static List<Tool> Count(IEnumerable<Tool> tools, Action onTrouble) =>
        tools.Select(t => new Tool
        {
            Name = t.Name,
            Description = t.Description,
            InputSchema = t.InputSchema,
            Run = async (input, ct) =>
            {
                try
                {
                    var r = await t.Run(input, ct);
                    if (r.Length > 4 && r[3] == ' ' && (r.StartsWith("429", StringComparison.Ordinal) || (r[0] == '5' && char.IsAsciiDigit(r[1]) && char.IsAsciiDigit(r[2]))))
                        onTrouble();
                    return r;
                }
                catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    onTrouble();
                    throw;
                }
            },
        }).ToList();

    /// <summary>道具が戻るのを待っている</summary>
    public static bool Waiting(Question q, DateTimeOffset now) => Time.Parse(q.RetryAfter) > now;
}
