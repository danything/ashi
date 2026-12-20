using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>RunCleanup の 1 回分 (消した数と残り)</summary>
public sealed record CleanupResult(int Deleted, int Left);

/// <summary>
/// X のアカウントの前の用途の投稿を消す (legs/x-cleanup.ts。2026-09-25、DoanyBot に録画のエンコード通知が 5,414 件あった)。
/// 状態の型 Core.XCleanup と名前がぶつかるので、モジュールは XCleanupLeg にした。
///
/// - ID は X のアーカイブの data/tweets.js から取る。API の一覧は新しい 3,200 件までしか返さず、
///   読み取りは 1 件 0.005 ドルかかるので、アーカイブのほうが全件取れて安い
/// - 消すのは Ashi をつなぐより前の投稿だけ。Ashi の投稿は消さない
/// - 削除は 15 分に 50 件まで (X の上限)。RunCleanup を 15 分ごとに呼ぶ
/// </summary>
public static partial class XCleanupLeg
{
    public const int CleanupBatch = 50;
    public const int CleanupEveryMs = 15 * 60_000;

    [GeneratedRegex(@"^[A-Za-z]{3} ([A-Za-z]{3} \d{2} \d{2}:\d{2}:\d{2}) ([+-]\d{2})(\d{2}) (\d{4})$")]
    private static partial Regex TwitterDate();

    /// <summary>
    /// new Date(created_at)。アーカイブの形 ("Sat Aug 09 10:00:00 +0000 2026") と ISO を読む。
    /// 曜日は JS と同じく見ない (合っていなくても読む)。読めなければ null (JS の Invalid Date)
    /// </summary>
    internal static DateTimeOffset? ParseCreatedAt(string s)
    {
        var m = TwitterDate().Match(s);
        if (m.Success &&
            DateTimeOffset.TryParseExact($"{m.Groups[1].Value} {m.Groups[2].Value}:{m.Groups[3].Value} {m.Groups[4].Value}",
                "MMM dd HH:mm:ss zzz yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            return t;
        return Time.Parse(s);
    }

    /// <summary>
    /// アーカイブの tweets.js (`window.YTD.tweets.part0 = [...]`) から、消してよい投稿の ID を取り出す。
    /// before より後に作られたもの (Ashi をつないだ後) と、keep に入っているものは外す
    /// </summary>
    public static List<string> ParseArchive(string text, DateTimeOffset before, IReadOnlySet<string> keep)
    {
        var start = text.IndexOf('[', StringComparison.Ordinal);
        if (start < 0) throw new FormatException("tweets.js の形ではない(配列が見つからない)");
        var list = JsonNode.Parse(text[start..]);
        var ids = new List<string>();
        foreach (var item in XShared.Arr(list))
        {
            var tw = item?["tweet"];
            var id = XShared.Str(tw?["id_str"]) ?? XShared.Str(tw?["id"]);
            if (string.IsNullOrEmpty(id) || keep.Contains(id)) continue;
            var created = XShared.Str(tw?["created_at"]);
            var at = string.IsNullOrEmpty(created) ? null : ParseCreatedAt(created);
            if (at is { } a && a >= before) continue;
            ids.Add(id);
        }
        return ids.Distinct().ToList();
    }

    /// <summary>Ashi が投稿したもの (消さない)</summary>
    public static HashSet<string> AshiPostIds(Store store) =>
        store.Conversations().SelectMany(c => c.Messages.Where(m => m.ByAshi).Select(m => m.Id)).ToHashSet();

    public static XCleanup StartCleanup(Store store, List<string> ids, DateTimeOffset now)
    {
        var c = new XCleanup
        {
            Total = ids.Count,
            Remaining = ids,
            Deleted = 0,
            Failed = [],
            StartedAt = Time.Iso(now),
        };
        store.SaveXCleanup(c);
        store.Log("x-cleanup-started", new JsonObject { ["total"] = ids.Count });
        return c;
    }

    /// <summary>その投稿を消せない理由のエラー (400・403)。ほかはやり直せば消せる見込みがある</summary>
    private static bool IsPermanent(int status) => status is 400 or 403;

    /// <summary>消せなかった投稿を、残りに戻してもう一度回す</summary>
    public static XCleanup? RetryFailed(Store store)
    {
        var c = store.XCleanup();
        if (c is null || c.Failed.Count == 0) return c;
        var next = c with
        {
            Remaining = [.. c.Remaining, .. c.Failed],
            Failed = [],
            LastError = null,
        };
        store.SaveXCleanup(next);
        store.Log("x-cleanup-retried", new JsonObject { ["count"] = c.Failed.Count });
        return next;
    }

    /// <summary>50 件まで消す。一時的なエラー (429・402・5xx など) なら今回はそこで止め、次の回に回す</summary>
    public static async Task<CleanupResult?> RunCleanup(
        Store store, DateTimeOffset now, Func<string, string?>? env = null, HttpClient? http = null)
    {
        var c = store.XCleanup();
        if (c is null || c.Remaining.Count == 0 || store.XAccount() is null) return null;
        var keep = AshiPostIds(store);
        var deleted = 0;
        string? lastError = null;
        var done = new List<string>();
        var failed = new List<string>();
        foreach (var id in c.Remaining.Take(CleanupBatch))
        {
            if (keep.Contains(id))
            {
                done.Add(id);
                continue;
            }
            try
            {
                await X.Call(store, HttpMethod.Delete, $"tweets/{id}", null, now, env, http);
                deleted++;
                done.Add(id);
            }
            catch (Exception e)
            {
                var status = e is XException x ? x.Status : 0;
                if (status == 404)
                {
                    // もう無い
                    done.Add(id);
                    continue;
                }
                lastError = XShared.Slice(e.Message, 0, 300);
                // 上限・認証・残高・X の側の不調・通信の失敗は、その投稿のせいではないので次の回に回す。
                // 残高不足 (402) の間の 304 件を「消せなかった」にして、二度と回らなくなっていた (2026-10-03)
                if (!IsPermanent(status)) break;
                failed.Add(id);
                done.Add(id);
            }
        }
        var gone = done.ToHashSet();
        var allFailed = c.Failed.Concat(failed).ToList();
        var next = c with
        {
            Remaining = c.Remaining.Where(id => !gone.Contains(id)).ToList(),
            Deleted = c.Deleted + deleted,
            Failed = allFailed.Skip(Math.Max(0, allFailed.Count - 500)).ToList(),
            LastRunAt = Time.Iso(now),
            LastError = lastError,
        };
        store.SaveXCleanup(next);
        if (next.Remaining.Count == 0)
            store.Log("x-cleanup-finished", new JsonObject
            {
                ["deleted"] = next.Deleted,
                ["failed"] = next.Failed.Count,
            });
        return new CleanupResult(deleted, next.Remaining.Count);
    }
}
