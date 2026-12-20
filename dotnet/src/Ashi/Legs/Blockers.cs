using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>
/// 弾かれたこと (権限・鍵・課金・巡回の失敗)。人が手を打つまで進めないものを集め、持ち主に知らせる (blockers.ts)。
///
/// - 同じ key は 1 件にまとめ、回数と最後の時刻を足す
/// - 初めて出たとき (片づいた後にまた出たときも) だけ通知する (NOTIFY_WEBHOOK_URL。Slack / Mattermost 形式)
/// - 同じ先がうまくいったら自動で片づける (ResolveBlockers)。頭が知らせたものは人が片づける
/// </summary>
public static partial class Blockers
{
    public static bool IsOpen(BlockerRecord b) => string.IsNullOrEmpty(b.ResolvedAt);

    private static readonly HttpClient Http = new();

    /// <summary>Slack 互換の incoming webhook ({ text })。Mattermost もこの形で受ける</summary>
    public static readonly Func<string, Task> WebhookNotify = async text =>
    {
        var url = Environment.GetEnvironmentVariable("NOTIFY_WEBHOOK_URL")?.Trim();
        if (string.IsNullOrEmpty(url)) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(10_000));
            using var body = new StringContent(Json.Stringify(new JsonObject { ["text"] = text }), Encoding.UTF8, "application/json");
            using var res = await Http.PostAsync(url, body, cts.Token);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            Console.Error.WriteLine($"[ashi] 通知を送れなかった {e}");
        }
    };

    public static async Task<bool> RaiseBlocker(Store store, string source, Blockage b, DateTimeOffset now, Func<string, Task>? notify = null)
    {
        notify ??= WebhookNotify;
        bool fresh;
        lock (store.Gate)
        {
            var all = store.Blockers();
            var prev = all.GetValueOrDefault(b.Key);
            fresh = prev is null || !IsOpen(prev);
            var rec = new BlockerRecord
            {
                Key = b.Key,
                Title = b.Title,
                Remedy = b.Remedy,
                Detail = b.Detail,
                Source = source,
                FirstAt = fresh ? Time.Iso(now) : prev!.FirstAt,
                LastAt = Time.Iso(now),
                Count = fresh ? 1 : prev!.Count + 1,
            };
            all[b.Key] = rec;
            store.SaveBlockers(all);
        }
        if (fresh)
        {
            store.Log("blocked", new JsonObject { ["key"] = b.Key, ["title"] = b.Title });
            var originEnv = Environment.GetEnvironmentVariable("ASHI_ORIGIN");
            var origin = !string.IsNullOrEmpty(originEnv) ? $"\n{originEnv}/blocked" : "";
            var detail = !string.IsNullOrEmpty(b.Detail) ? $"\n> {Js.Slice(b.Detail, 0, 300)}" : "";
            await notify($"Ashi が弾かれた: {b.Title}{detail}\n\n{b.Remedy}{origin}");
        }
        return fresh;
    }

    /// <summary>key が prefix で始まる開いたものを片づける (同じ先がうまくいったとき)</summary>
    public static void ResolveBlockers(Store store, string prefix, DateTimeOffset now)
    {
        lock (store.Gate)
        {
            var all = store.Blockers();
            var changed = false;
            foreach (var (k, b) in all.ToList())
            {
                if (IsOpen(b) && (k == prefix || k.StartsWith(prefix, StringComparison.Ordinal)))
                {
                    all[k] = b with { ResolvedAt = Time.Iso(now) };
                    changed = true;
                }
            }
            if (changed) store.SaveBlockers(all);
        }
    }

    public static List<BlockerRecord> OpenBlockers(Store store) =>
        store.Blockers().Values.Where(IsOpen).OrderByDescending(b => b.LastAt, StringComparer.Ordinal).ToList();

    /// <summary>頭に見せる、いま弾かれていること</summary>
    public static string BlockersText(Store store)
    {
        var open = OpenBlockers(store);
        return open.Count > 0 ? string.Join("\n", open.Select(b => $"- {b.Title}({b.Count} 回)")) : "(無い)";
    }

    // ---- 巡回と fetch_url の失敗を、人が直せる形に言い換える

    private const string GithubTokenHowto =
        "https://github.com/settings/personal-access-tokens/new で fine-grained token を作る(Repository access は Public repositories、権限は何も付けない)。サーバーの環境変数 `GITHUB_TOKEN` に入れて再起動する。";

    [GeneratedRegex("FORGEJO_(URL|TOKEN)")]
    private static partial Regex ForgejoEnv();

    [GeneratedRegex("40[13]")]
    private static partial Regex Denied();

    [GeneratedRegex("40[13]|429")]
    private static partial Regex DeniedOrLimited();

    public static Blockage FeedBlockage(Feed feed, string error)
    {
        var key = $"feed:{feed.Id}";
        if (feed.Kind == "x")
        {
            if (error.Contains("X_BEARER_TOKEN", StringComparison.Ordinal))
            {
                return new Blockage
                {
                    Key = key,
                    Title = "X を読む鍵が無い",
                    Detail = error,
                    Remedy = "https://developer.x.com/en/portal/dashboard で Project と App を作り、ユーザーのポストを読めるプラン(有料)にして Bearer Token を発行する。サーバーの環境変数 `X_BEARER_TOKEN` に入れて再起動する。X を読まないなら設定の画面の足跡から外す。",
                };
            }
            return new Blockage
            {
                Key = key,
                Title = "X に弾かれた",
                Detail = error,
                Remedy = "Bearer Token が失効したか、プランが users/:id/tweets を読めない。developer.x.com で鍵を作り直すかプランを確かめ、`X_BEARER_TOKEN` を差し替える。",
            };
        }
        if (feed.Kind == "forgejo")
        {
            if (ForgejoEnv().IsMatch(error) || Denied().IsMatch(error))
            {
                return new Blockage
                {
                    Key = key,
                    Title = "Forgejo を読む鍵が無いか、通らない",
                    Detail = error,
                    Remedy = "https://fj.doany.io/user/settings/applications でアクセストークンを作る(権限は read:user と read:repository だけ)。Infisical の /ashi/ashi-secrets に `forgejo-token` として入れる。`FORGEJO_URL` は deploy/deployment.yaml に書いてある(クラスタの中の Service)。",
                };
            }
            return new Blockage
            {
                Key = key,
                Title = $"Forgejo の {feed.Target} を読めない",
                Detail = error,
                Remedy = "ユーザー名が合っているか設定の画面の足跡を、Forgejo が動いているかを確かめる。",
            };
        }
        if (feed.Kind == "github")
        {
            if (DeniedOrLimited().IsMatch(error))
            {
                return new Blockage
                {
                    Key = key,
                    Title = "GitHub の読み取りが弾かれた(回数の上限か鍵)",
                    Detail = error,
                    Remedy = $"鍵無しは 1 時間 60 回まで。{GithubTokenHowto} 既に入れているなら、期限切れでないか確かめる。",
                };
            }
            return new Blockage
            {
                Key = key,
                Title = $"GitHub の {feed.Target} を読めない",
                Detail = error,
                Remedy = "ユーザー名が合っているか設定の画面の足跡を確かめる。",
            };
        }
        return new Blockage
        {
            Key = key,
            Title = $"足跡 {feed.Id} を読めない",
            Detail = error,
            Remedy = Denied().IsMatch(error)
                ? "フィードがログインを求めている。公開のフィード URL に替えるか、読ませたい記事を「持ち主」の画面で貼り付ける。"
                : "設定の画面の足跡の URL が今も有効か確かめる(記事一覧のページではなく RSS / Atom の URL)。",
        };
    }

    /// <summary>頭の fetch_url がプライベートアドレスを読もうとしたとき (TS の status: "private")</summary>
    public static Blockage FetchPrivateBlockage() => new()
    {
        Key = "fetch:private",
        Title = "手元のネットワークを読もうとして止めた",
        Remedy = "ガードレールで、プライベートアドレス(クラスタの中・家の LAN)は読まない。読ませたい中身があれば「持ち主」の画面で貼り付ける。",
    };

    /// <summary>頭の fetch_url が弾かれたとき。Ashi は読むだけなので、ログインや鍵の要るページには入らない</summary>
    public static Blockage? FetchBlockage(string host, string status) =>
        status == "private" ? FetchPrivateBlockage() : null;

    /// <summary>頭の fetch_url が弾かれたとき (HTTP の状態)</summary>
    public static Blockage? FetchBlockage(string host, int status)
    {
        if (status is not (401 or 403 or 407 or 451)) return null;
        return new Blockage
        {
            Key = $"fetch:{host}",
            Title = $"{host} に弾かれた({status})",
            Remedy = "ログインが要るか、ロボットを締め出しているページ。Ashi は読むだけの足なのでログインはしない。ロボットの締め出しなら、Ashi は Wayback Machine の写しを探し、読めたらここは消える。要る中身なら「持ち主」の画面で貼り付けるか、公開されている別の出典を話しかけて教える。",
        };
    }
}
