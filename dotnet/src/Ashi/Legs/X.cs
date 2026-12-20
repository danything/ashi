using System.Buffers.Text;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>X の呼び出しで返ったエラー。status は HTTP の状態 (つながっていない・ID が無いなどは 0)</summary>
public sealed class XException(string message, int status) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>X の認可の途中で持っておくもの (state と PKCE の verifier)</summary>
public sealed record XPending(string State, string Verifier);

/// <summary>返信の宛先 (返す相手の投稿と、その会話)</summary>
public sealed record XReplyTo(string TweetId, string ConversationId);

/// <summary>
/// Ashi の X アカウント (投稿・返信・メンションを読む)。作りは xool (x.doany.io) に倣った。
///
/// - 認証は OAuth 2.0 + PKCE (S256)。スコープは tweet.read tweet.write users.read offline.access
/// - トークンは状態ディレクトリの x.json (0600)。頭にも画面にも出さない。401 ならリフレッシュして 1 回だけやり直す
/// - X の API は従量課金 (読み 1 件 0.005・投稿 1 件 0.015 ドル、URL 入りの投稿は 0.2 ドル)。呼ぶたびに今日の予算の xUsd に付け、
///   設定の x.dailyUsd・投稿と返信の数の上限で止める (guard は CanPost / CanReply)
/// </summary>
public static partial class X
{
    private const string Api = "https://api.x.com/2";
    public const double ReadUsd = 0.005;
    public const double WriteUsd = 0.015;
    /// <summary>URL を含む投稿は 1 件 0.2 ドル (普通の投稿の 13 倍、2026-09 の料金表)</summary>
    public const double WriteUrlUsd = 0.2;
    public const string XScopes = "tweet.read tweet.write users.read offline.access";

    /// <summary>引数で HttpClient を渡されなかったときに使う (fetch の代わり)</summary>
    internal static readonly HttpClient DefaultHttp = new();

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(15_000);

    [GeneratedRegex("https?://", RegexOptions.IgnoreCase)]
    private static partial Regex HasUrl();

    [GeneratedRegex("https?://[^" + Js.S + "]+")]
    private static partial Regex UrlRun();

    [GeneratedRegex("https?://[^" + Js.S + "]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRunI();

    [GeneratedRegex("@[A-Za-z0-9_]+")]
    private static partial Regex Mention();

    public static double WriteUsdOf(string text) => HasUrl().IsMatch(text) ? WriteUrlUsd : WriteUsd;

    public static bool XConfigured(Func<string, string?>? env = null)
    {
        var e = Js.Env(env);
        return !string.IsNullOrEmpty(e("X_CLIENT_ID")) && !string.IsNullOrEmpty(e("X_CLIENT_SECRET"));
    }

    // `${undefined}` は "undefined" になる (TS と同じ)
    private static string Basic(Func<string, string?> env) =>
        "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{env("X_CLIENT_ID") ?? "undefined"}:{env("X_CLIENT_SECRET") ?? "undefined"}"));

    public static (string Url, XPending Pending) XAuthorizeUrl(string redirectUri, Func<string, string?>? env = null)
    {
        var e = Js.Env(env);
        var pending = new XPending(
            Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24)),
            Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(48)));
        var query = Js.FormEncode([
            new("response_type", "code"),
            new("client_id", e("X_CLIENT_ID") ?? ""),
            new("redirect_uri", redirectUri),
            new("scope", XScopes),
            new("state", pending.State),
            new("code_challenge", Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(pending.Verifier)))),
            new("code_challenge_method", "S256"),
        ]);
        return ($"https://x.com/i/oauth2/authorize?{query}", pending);
    }

    /// <summary>応答の本文を JSON として読む。読めなければ {} (res.json().catch(() => ({})))</summary>
    private static async Task<JsonNode> ReadJsonOrEmpty(HttpResponseMessage res, CancellationToken ct)
    {
        try
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            return Json.TryParse(text) ?? new JsonObject();
        }
        catch (HttpRequestException) { return new JsonObject(); }
    }

    private static async Task<JsonNode> Token(IEnumerable<KeyValuePair<string, string>> body, Func<string, string?> env, HttpClient http)
    {
        using var cts = new CancellationTokenSource(Timeout);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{Api}/oauth2/token")
        {
            Content = new StringContent(Js.FormEncode(body)),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
        req.Headers.TryAddWithoutValidation("authorization", Basic(env));
        using var res = await http.SendAsync(req, cts.Token);
        return await ReadJsonOrEmpty(res, cts.Token);
    }

    private static double ExpiresIn(JsonNode t) => Js.Num(t["expires_in"]) ?? 7200;

    /// <summary>認可コードをトークンに換え、誰のアカウントかを確かめて保存する</summary>
    public static async Task<XAccount> XFinishLogin(
        Store store, string code, string redirectUri, XPending pending, DateTimeOffset now,
        Func<string, string?>? env = null, HttpClient? http = null)
    {
        var e = Js.Env(env);
        http ??= DefaultHttp;
        var t = await Token([
            new("grant_type", "authorization_code"),
            new("code", code),
            new("redirect_uri", redirectUri),
            new("code_verifier", pending.Verifier),
        ], e, http);
        var access = Js.Str(t["access_token"]);
        var refresh = Js.Str(t["refresh_token"]);
        if (string.IsNullOrEmpty(access) || string.IsNullOrEmpty(refresh))
            throw new InvalidOperationException(
                $"X のトークンに換えられない: {Js.Str(t["error_description"]) ?? Js.Str(t["error"]) ?? "理由なし"}");
        using var cts = new CancellationTokenSource(Timeout);
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{Api}/users/me");
        req.Headers.TryAddWithoutValidation("authorization", $"Bearer {access}");
        using var me = await http.SendAsync(req, cts.Token);
        var body = await ReadJsonOrEmpty(me, cts.Token);
        if (body["data"] is not JsonObject data)
            throw new InvalidOperationException($"X のアカウントを確かめられない({(int)me.StatusCode})");
        ChargeX(store, now, ReadUsd);
        var account = new XAccount
        {
            UserId = Js.Str(data["id"]) ?? "",
            Username = Js.Str(data["username"]) ?? "",
            AccessToken = access,
            RefreshToken = refresh,
            ExpiresAt = Time.Iso(now.AddMilliseconds(ExpiresIn(t) * 1000)),
            ConnectedAt = Time.Iso(now),
        };
        store.SaveXAccount(account);
        return account;
    }

    /// <summary>今日の予算に X の分を付ける。kind は post / reply</summary>
    public static void ChargeX(Store store, DateTimeOffset now, double usd, string? kind = null)
    {
        var day = Time.LocalDay(now);
        store.UpdateBudget(day, b => b with
        {
            XUsd = (b.XUsd ?? 0) + usd,
            XPosts = (b.XPosts ?? 0) + (kind == "post" ? 1 : 0),
            XReplies = (b.XReplies ?? 0) + (kind == "reply" ? 1 : 0),
        });
    }

    /// <summary>いま X を使ってよいか (つながっていて、有効で、今日の額が残っている)</summary>
    public static bool XReady(Store store, Config cfg, DateTimeOffset now)
    {
        if (!cfg.X.Enabled || store.XAccount() is null) return false;
        return (store.Budget(Time.LocalDay(now)).XUsd ?? 0) + WriteUsd <= cfg.X.DailyUsd;
    }

    public static bool CanPost(Store store, Config cfg, DateTimeOffset now) =>
        XReady(store, cfg, now) && (store.Budget(Time.LocalDay(now)).XPosts ?? 0) < cfg.X.MaxPostsPerDay;

    public static bool CanReply(Store store, Config cfg, DateTimeOffset now) =>
        XReady(store, cfg, now) && (store.Budget(Time.LocalDay(now)).XReplies ?? 0) < cfg.X.MaxRepliesPerDay;

    /// <summary>
    /// X の文字数 (重み付き)。CJK などは 2、ラテン文字などは 1、URL は 23。上限は 280
    /// (日本語だけなら 140 字)
    /// </summary>
    public static int XLength(string text)
    {
        var n = 0;
        var withoutUrls = UrlRun().Replace(text, _ =>
        {
            n += 23;
            return "";
        });
        foreach (var r in withoutUrls.EnumerateRunes())
        {
            var c = r.Value;
            var light =
                (c >= 0x0000 && c <= 0x10ff) ||
                (c >= 0x2000 && c <= 0x200d) ||
                (c >= 0x2010 && c <= 0x201f) ||
                (c >= 0x2032 && c <= 0x2037);
            n += light ? 1 : 2;
        }
        return n;
    }

    private static async Task<HttpResponseMessage> Send(HttpClient http, HttpMethod method, string path, JsonNode? body, string tok)
    {
        using var cts = new CancellationTokenSource(Timeout);
        using var req = new HttpRequestMessage(method, $"{Api}/{path}");
        req.Headers.TryAddWithoutValidation("authorization", $"Bearer {tok}");
        if (body is not null)
        {
            req.Content = new StringContent(Json.Stringify(body));
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        var res = await http.SendAsync(req, cts.Token);
        // 本文は 15 秒の中で読み切っておく (fetch の signal は本文の読みにも効く)
        await res.Content.LoadIntoBufferAsync(cts.Token);
        return res;
    }

    /// <summary>トークンの更新は 1 回ずつ (X の refresh token は 1 回使うと無効になるので、2 本で同時に使うと切れる)</summary>
    private static readonly SemaphoreSlim RefreshGate = new(1, 1);

    /// <summary>
    /// トークンを更新する。待っている間に別の呼び出しが更新していて、まだ期限内ならそれを使う。
    /// 書くのはトークンの 3 項目だけ (間に進んだ lastMentionId などを巻き戻さない)
    /// </summary>
    private static async Task<XAccount> Refresh(Store store, XAccount used, DateTimeOffset now, Func<string, string?> e, HttpClient http)
    {
        await RefreshGate.WaitAsync();
        try
        {
            var cur = store.XAccount() ?? throw new XException("X のアカウントがつながっていない", 0);
            if (cur.AccessToken != used.AccessToken && Time.Ms(cur.ExpiresAt) - Time.Ms(now) >= 60_000) return cur;
            var t = await Token([
                new("grant_type", "refresh_token"),
                new("refresh_token", cur.RefreshToken),
                new("client_id", e("X_CLIENT_ID") ?? ""),
            ], e, http);
            var access = Js.Str(t["access_token"]);
            if (string.IsNullOrEmpty(access))
                throw new XException($"X のトークンを更新できない。/x からつなぎ直す({Js.Str(t["error"]) ?? "理由なし"})", 401);
            var refresh = Js.Str(t["refresh_token"]);
            var expires = Time.Iso(now.AddMilliseconds(ExpiresIn(t) * 1000));
            XAccount? saved = null;
            // 更新を待つ間に持ち主が切っていたら (null)、書き戻してつながりを戻さない
            store.UpdateXAccount(c => saved = c is null ? null : c with
            {
                AccessToken = access,
                RefreshToken = refresh ?? c.RefreshToken,
                ExpiresAt = expires,
            });
            return saved ?? throw new XException("X のアカウントがつながっていない", 0);
        }
        finally
        {
            RefreshGate.Release();
        }
    }

    /// <summary>トークン付きで X を呼ぶ。401 ならリフレッシュして 1 回だけやり直す。method は GET / POST / DELETE</summary>
    public static async Task<JsonNode> Call(
        Store store, HttpMethod method, string path, JsonNode? body, DateTimeOffset now,
        Func<string, string?>? env, HttpClient? http)
    {
        var e = Js.Env(env);
        http ??= DefaultHttp;
        var account = store.XAccount() ?? throw new XException("X のアカウントがつながっていない", 0);
        // 期限が近ければ先にリフレッシュする
        var expiring = Time.Ms(account.ExpiresAt) - Time.Ms(now) < 60_000;
        var res = expiring ? null : await Send(http, method, path, body, account.AccessToken);
        try
        {
            if (res is null || (int)res.StatusCode == 401)
            {
                account = await Refresh(store, account, now, e, http);
                res?.Dispose();
                res = await Send(http, method, path, body, account.AccessToken);
            }
            var text = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
                throw new XException($"X {(int)res.StatusCode}: {Js.Slice(text, 0, 300)}", (int)res.StatusCode);
            return text != "" ? JsonNode.Parse(text) ?? new JsonObject() : new JsonObject();
        }
        finally
        {
            res?.Dispose();
        }
    }

    private static XConversation FindOrAdd(List<XConversation> convs, string cid, DateTimeOffset now)
    {
        var c = convs.FirstOrDefault(x => x.Id == cid);
        if (c is null)
        {
            c = new XConversation { Id = cid, Messages = [], Pending = [], LastAt = Time.Iso(now) };
            convs.Add(c);
        }
        return c;
    }

    /// <summary>a.lastAt.localeCompare(b.lastAt) で並べ、古いものから捨てて 100 件に</summary>
    internal static List<XConversation> KeepRecent(List<XConversation> convs) =>
        convs.OrderBy(c => c.LastAt, StringComparer.Ordinal).TakeLast(100).ToList();

    /// <summary>
    /// 新しいメンションを読み、会話に足す。間隔の下限と額の上限は足が見る。
    /// 返すのは新しく届いた件数。everyMinutes は見に行く間隔 (分)。ストリームが張れている間は長くする
    /// </summary>
    public static async Task<int> FetchMentions(
        Store store, Config cfg, DateTimeOffset now,
        Func<string, string?>? env = null, HttpClient? http = null, double? everyMinutes = null)
    {
        var every = everyMinutes ?? cfg.X.MentionsEveryMinutes;
        var account = store.XAccount();
        if (account is null || !XReady(store, cfg, now)) return 0;
        if (!string.IsNullOrEmpty(account.LastMentionsAt) &&
            Time.Ms(now) - Time.Ms(account.LastMentionsAt) < every * 60_000)
            return 0;
        var ps = new List<KeyValuePair<string, string>>
        {
            new("max_results", "10"),
            new("tweet.fields", "author_id,conversation_id,created_at,referenced_tweets"),
            new("expansions", "author_id"),
            new("user.fields", "username"),
        };
        if (!string.IsNullOrEmpty(account.LastMentionId)) ps.Add(new("since_id", account.LastMentionId));
        var r = await Call(store, HttpMethod.Get, $"users/{account.UserId}/mentions?{Js.FormEncode(ps)}", null, now, env, http);
        var tweets = Js.Arr(r["data"]);
        ChargeX(store, now, ReadUsd * Math.Max(1, tweets.Count));
        var users = new Dictionary<string, string>();
        foreach (var u in Js.Arr(r["includes"]?["users"]))
            if (Js.Str(u?["id"]) is { } id) users[id] = Js.Str(u?["username"]) ?? "";
        // 読んでから書くまでを錠の中で (ストリームの受け取りと返事の片づけが同じファイルを直す)
        lock (store.Gate)
        {
            var convs = store.Conversations();
            foreach (var t in Enumerable.Reverse(tweets))
            {
                var author = Js.Str(t?["author_id"]);
                if (author == account.UserId) continue;
                var tid = Js.Str(t?["id"]) ?? "";
                var cid = Js.Str(t?["conversation_id"]) ?? tid;
                var c = FindOrAdd(convs, cid, now);
                if (c.Messages.Any(m => m.Id == tid)) continue;
                c.Messages.Add(new XMessage
                {
                    Id = tid,
                    AuthorId = author ?? "",
                    Username = users.TryGetValue(author ?? "", out var name) ? name : "?",
                    // 来客の言葉。材料としてだけ読む (頭にもそう伝える)。長すぎるものは切る
                    Text = Js.Slice(Js.Str(t?["text"]) ?? "", 0, 1000),
                    At = Js.Str(t?["created_at"]) ?? Time.Iso(now),
                    ByAshi = false,
                    ReplyTo = Js.Str(Js.Arr(t?["referenced_tweets"])
                        .FirstOrDefault(x => Js.Str(x?["type"]) == "replied_to")?["id"]),
                });
                c.Pending.Add(tid);
                c.LastAt = Time.Iso(now);
            }
            // 古い会話から捨てて 100 件に保つ
            store.SaveConversations(KeepRecent(convs));
            store.SaveXAccount((store.XAccount() ?? account) with
            {
                LastMentionId = Js.Str(r["meta"]?["newest_id"]) ?? account.LastMentionId,
                LastMentionsAt = Time.Iso(now),
            });
        }
        return tweets.Count;
    }

    /// <summary>投稿する (replyTo があれば返信)。投稿した会話に Ashi の言葉として残す</summary>
    public static async Task<string> PostToX(
        Store store, string text, DateTimeOffset now, XReplyTo? replyTo = null,
        Func<string, string?>? env = null, HttpClient? http = null)
    {
        var account = store.XAccount() ?? throw new XException("X のアカウントがつながっていない", 0);
        var body = new JsonObject { ["text"] = text };
        if (replyTo is not null) body["reply"] = new JsonObject { ["in_reply_to_tweet_id"] = replyTo.TweetId };
        var r = await Call(store, HttpMethod.Post, "tweets", body, now, env, http);
        var id = Js.Str(r["data"]?["id"]);
        if (string.IsNullOrEmpty(id)) throw new XException("X が投稿の ID を返さなかった", 0);
        ChargeX(store, now, WriteUsdOf(text), replyTo is not null ? "reply" : "post");
        lock (store.Gate)
        {
            var convs = store.Conversations();
            var c = FindOrAdd(convs, replyTo?.ConversationId ?? id, now);
            c.Messages.Add(new XMessage
            {
                Id = id,
                AuthorId = account.UserId,
                Username = account.Username,
                Text = text,
                At = Time.Iso(now),
                ByAshi = true,
                ReplyTo = replyTo?.TweetId,
            });
            c.LastAt = Time.Iso(now);
            store.SaveConversations(convs);
        }
        return id;
    }

    /// <summary>返事を考える会話 (pending のあるもの)。古い順</summary>
    public static List<XConversation> PendingConversations(Store store) =>
        store.Conversations().Where(c => c.Pending.Count > 0).OrderBy(c => c.LastAt, StringComparer.Ordinal).ToList();

    /// <summary>返事を考え終えた (返した・返さないと決めた) メンションを pending から外す</summary>
    public static void Settle(Store store, string conversationId, IReadOnlyList<string> mentionIds) =>
        store.UpdateConversations(cs => cs
            .Select(c => c.Id == conversationId ? c with { Pending = c.Pending.Where(p => !mentionIds.Contains(p)).ToList() } : c)
            .ToList());

    /// <summary>X のつまずきを、人が直せる形に</summary>
    public static Blockage XBlockage(Exception e)
    {
        var status = e is XException x ? x.Status : 0;
        var detail = e.Message;
        if (status is 401 or 403)
            return new Blockage
            {
                Key = "x:auth",
                Title = "X のアカウントの鍵が通らない",
                Detail = detail,
                Remedy = "/x からアカウントをつなぎ直す。403 が続くなら、X の開発者ポータルでアプリの権限が Read and write になっているか、プランで投稿と読み取りができるかを確かめる。",
            };
        if (status == 429)
            return new Blockage
            {
                Key = "x:limit",
                Title = "X の回数の上限に当たった",
                Detail = detail,
                Remedy = "しばらく待てば戻る。続くなら設定の画面でメンションを見に行く間隔を長くする。",
            };
        if (status == 402)
            return new Blockage
            {
                Key = "x:billing",
                Title = "X の API の残高が足りない",
                Detail = detail,
                Remedy = "X の開発者ポータルでクレジットを足す。Ashi の 1 日の上限は設定の画面の X で変えられる。",
            };
        return new Blockage
        {
            Key = "x:error",
            Title = "X でつまずいた",
            Detail = detail,
            Remedy = "続くようなら /x の様子と足どりを見る。",
        };
    }

    /// <summary>
    /// 話の流れと関係の無い、リンクだけの返信か。@宛先と URL を除いて、ほとんど何も残らないもの。
    /// 消さずに分けて見せ、返事を考える材料からは外す (Ashi の改善案、2026-09-25)
    /// </summary>
    public static bool LooksUnrelated(string text)
    {
        if (!HasUrl().IsMatch(text)) return false;
        var rest = Mention().Replace(UrlRunI().Replace(text, ""), "");
        // /[\s\p{P}\p{S}]/gu: コードポイントごとに見る (.NET の正規表現は UTF-16 の単位で見るので、絵文字の記号が落ちない)
        var n = 0;
        foreach (var r in rest.EnumerateRunes())
        {
            if (r.IsBmp && Js.IsSpace((char)r.Value)) continue;
            var cat = Rune.GetUnicodeCategory(r);
            if (cat is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation
                or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation
                or UnicodeCategory.OtherPunctuation or UnicodeCategory.MathSymbol or UnicodeCategory.CurrencySymbol
                or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol)
                continue;
            n += r.Utf16SequenceLength;
        }
        return n <= 8;
    }
}
