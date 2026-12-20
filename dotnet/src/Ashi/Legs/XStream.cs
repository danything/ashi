using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>ReadStream の結果 (張れたか・状態)</summary>
public sealed record StreamResult(bool Ok, int Status);

/// <summary>
/// X Activity API で、Ashi へのメンションと返信をその場で受け取る (見に行く方式だと返事が遅れた)。
///
/// - 購読: post.mention.create (@メンション) と post.reply.create (Ashi の投稿への直接の返信) を、
///   Ashi のアカウントの user_id で。非公開のイベントなので、Ashi の利用者トークン (tweet.read) で作る。
///   一覧はアプリの鍵で読む (利用者トークンだと 403)
/// - 受け取り: GET /2/activity/stream を張りっぱなしにする (アプリの Bearer)。外に受け口を開けずに済む
/// - 料金: 届いたイベント 1 件ごとに投稿の読み取り 1 件分 (0.005 ドル)。見に行く方式と同じ
/// - backfill_minutes (切れていた間の分をもらう) は今のプランでは 400 になる。切れていた間の分は見に行く方式が拾う
/// - X は最初の keep-alive (約 20 秒後) と一緒にヘッダーを返すので、つながるまで 20 秒ほどかかる
/// - 切れたら少し待って張り直す。張れないとき (Bearer が別のアプリなど) は、見に行く方式が 5 分おきに回る
/// </summary>
public static class XStream
{
    private const string Api = "https://api.x.com/2";
    public static readonly string[] StreamEvents = ["post.mention.create", "post.reply.create"];

    /// <summary>Ashi のアカウントの購読が無ければ作る。作ったものの event_type を返す</summary>
    public static async Task<List<string>> EnsureSubscriptions(
        Store store, DateTimeOffset now, Func<string, string?>? env = null, HttpClient? http = null)
    {
        var e = Js.Env(env);
        http ??= X.DefaultHttp;
        var account = store.XAccount();
        if (account is null) return [];
        // 一覧はアプリの鍵 (Bearer) で読む。利用者トークンで読むと 403 になる (2026-09-25、これで
        // 「X Activity API が使えない」と取り違えていた)。作るほうは利用者トークン (非公開のイベントなので)
        var bearer = e("X_BEARER_TOKEN");
        if (string.IsNullOrEmpty(bearer)) return [];
        JsonNode? list;
        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(15_000)))
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{Api}/activity/subscriptions");
            req.Headers.TryAddWithoutValidation("authorization", $"Bearer {bearer}");
            using var res = await http.SendAsync(req, cts.Token);
            var text = await res.Content.ReadAsStringAsync(cts.Token);
            if (!res.IsSuccessStatusCode)
                throw new XException($"X {(int)res.StatusCode}: {Js.Slice(text, 0, 300)}", (int)res.StatusCode);
            list = JsonNode.Parse(text);
        }
        var have = Js.Arr(list?["data"])
            .Where(s => Js.Str(s?["filter"]?["user_id"]) == account.UserId)
            .Select(s => Js.Str(s?["event_type"]) ?? "")
            .ToHashSet();
        var created = new List<string>();
        foreach (var eventType in StreamEvents)
        {
            if (have.Contains(eventType)) continue;
            await X.Call(store, HttpMethod.Post, "activity/subscriptions", new JsonObject
            {
                ["event_type"] = eventType,
                ["filter"] = new JsonObject { ["user_id"] = account.UserId },
                ["tag"] = "ashi",
            }, now, env, http);
            created.Add(eventType);
        }
        return created;
    }

    /// <summary>BigInt(s) (読めなければ null)</summary>
    private static BigInteger? JsBigInt(string s)
    {
        var t = Js.Trim(s);
        if (t == "") return BigInteger.Zero;
        return BigInteger.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static bool Newer(string? a, string b)
    {
        if (string.IsNullOrEmpty(a)) return true;
        return JsBigInt(b) is not { } bb || JsBigInt(a) is not { } aa || bb > aa;
    }

    /// <summary>
    /// 届いたイベントを会話に足して返事待ちにする。足したら true。
    /// Ashi 自身の投稿・重複は足さない。lastMentionId も進める (見に行く方式で同じものを読み直して払わないように)
    /// </summary>
    public static bool AcceptStreamEvent(Store store, string line, DateTimeOffset now)
    {
        var ev = Json.TryParse(line);
        if (ev is null) return false;
        var data = ev is JsonObject ? ev["data"] : null;
        var type = Js.Str(data?["event_type"]);
        var p = data?["payload"];
        var pid = Js.Str(p?["id"]);
        var ptext = Js.Str(p?["text"]);
        if (string.IsNullOrEmpty(type) || !StreamEvents.Contains(type) || string.IsNullOrEmpty(pid) || string.IsNullOrEmpty(ptext))
            return false;
        var author = Js.Str(p?["author_id"]);
        // 同じメンションを 2 回積まない (積んだかを見てから書くまでを錠の中で)
        lock (store.Gate)
        {
            var account = store.XAccount();
            if (account is null || author == account.UserId) return false;
            X.ChargeX(store, now, X.ReadUsd);
            var convs = store.Conversations();
            var cid = Js.Str(p?["conversation_id"]) ?? pid;
            var c = convs.FirstOrDefault(x => x.Id == cid);
            if (c is not null && c.Messages.Any(m => m.Id == pid)) return false;
            if (c is null)
            {
                c = new XConversation { Id = cid, Messages = [], Pending = [], LastAt = Time.Iso(now) };
                convs.Add(c);
            }
            var username = Js.Str(Js.Arr(data?["includes"]?["users"])
                .FirstOrDefault(u => Js.Str(u?["id"]) == author)?["username"]) ?? "?";
            c.Messages.Add(new XMessage
            {
                Id = pid,
                AuthorId = author ?? "",
                Username = username,
                Text = Js.Slice(ptext, 0, 1000),
                At = Js.Str(p?["created_at"]) ?? Time.Iso(now),
                ByAshi = false,
                ReplyTo = Js.Str(p?["in_reply_to_tweet_id"]) ?? Js.Str(Js.Arr(p?["referenced_tweets"])
                    .FirstOrDefault(r => Js.Str(r?["type"]) == "replied_to")?["id"]),
            });
            c.Pending.Add(pid);
            c.LastAt = Time.Iso(now);
            store.SaveConversations(X.KeepRecent(convs));
            if (Newer(account.LastMentionId, pid))
                store.SaveXAccount(account with { LastMentionId = pid });
            store.Log("mentions", new JsonObject { ["count"] = 1, ["via"] = "stream" });
            return true;
        }
    }

    /// <summary>
    /// ストリームを張りっぱなしにする。行ごとに onLine を呼ぶ。止めるのは signal。
    /// 返すのは、張れた (200 が返った) かどうか。切れたら呼び出し側が張り直す。onOpen は 200 が返ってつながったとき
    /// </summary>
    public static async Task<StreamResult> ReadStream(
        Action<string> onLine, CancellationToken signal,
        Func<string, string?>? env = null, HttpClient? http = null, Action? onOpen = null)
    {
        var e = Js.Env(env);
        http ??= X.DefaultHttp;
        var bearer = e("X_BEARER_TOKEN");
        if (string.IsNullOrEmpty(bearer)) return new StreamResult(false, 0);
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{Api}/activity/stream");
        req.Headers.TryAddWithoutValidation("authorization", $"Bearer {bearer}");
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, signal);
        if (!res.IsSuccessStatusCode) return new StreamResult(false, (int)res.StatusCode);
        onOpen?.Invoke();
        await using var body = await res.Content.ReadAsStreamAsync(signal);
        var decoder = new UTF8Encoding(false).GetDecoder();
        var bytes = new byte[8192];
        var chars = new char[8192 + 4];
        var buf = new StringBuilder();
        while (!signal.IsCancellationRequested)
        {
            var n = await body.ReadAsync(bytes, signal);
            if (n == 0) break;
            var m = decoder.GetChars(bytes, 0, n, chars, 0, flush: false);
            buf.Append(chars, 0, m);
            var s = buf.ToString();
            var i = s.IndexOf('\n', StringComparison.Ordinal);
            var from = 0;
            while (i >= 0)
            {
                var line = Js.Trim(s[from..i]);
                from = i + 1;
                // 空行はつながっている印 (keep-alive)
                if (line != "") onLine(line);
                i = s.IndexOf('\n', from);
            }
            buf.Clear().Append(s, from, s.Length - from);
        }
        return new StreamResult(true, (int)res.StatusCode);
    }
}
