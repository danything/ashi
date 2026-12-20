using System.Net;
using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.XTest;
using static Ashi.Tests.XTestExt;

namespace Ashi.Tests;

/// <summary>tests/x.test.ts のうち、x・x-stream・converse・post-now を直接呼ぶ部分 (歩みを通す部分は取りまとめ役が)</summary>
[TestClass]
public sealed class XTests
{
    private static readonly DateTimeOffset Now = Date("2026-09-25T12:00:00");

    private const string Mentions = """
        {
          "data": [
            {
              "id": "m2",
              "text": "@DoaRetail 片半球睡眠って人にもある?",
              "author_id": "u1",
              "conversation_id": "m2",
              "created_at": "2026-09-25T02:00:00Z"
            }
          ],
          "includes": { "users": [{ "id": "u1", "username": "someone" }] },
          "meta": { "newest_id": "m2" }
        }
        """;

    [TestMethod(DisplayName = "xLength: 日本語は 2、英数字は 1、URL は 23")]
    public void XLength()
    {
        Assert.AreEqual(6, X.XLength("あいう"));
        Assert.AreEqual(3, X.XLength("abc"));
        Assert.AreEqual(2 * 2 + 1 + 23, X.XLength("見て https://example.com/very/long/path"));
        Assert.AreEqual(280, X.XLength(new string('あ', 140)));
    }

    [TestMethod(DisplayName = "xAuthorizeUrl: PKCE は S256、スコープに書き込みとリフレッシュ")]
    public void AuthorizeUrl()
    {
        var (url, pending) = X.XAuthorizeUrl("https://as.doany.io/x/callback", Env);
        var u = new Uri(url);
        Assert.AreEqual("https://x.com/i/oauth2/authorize", u.GetLeftPart(UriPartial.Path));
        var q = u.Query.TrimStart('?').Split('&')
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => WebUtility.UrlDecode(p[1]));
        Assert.AreEqual("S256", q["code_challenge_method"]);
        Assert.AreEqual("tweet.read tweet.write users.read offline.access", q["scope"]);
        Assert.AreEqual(pending.State, q["state"]);
        Assert.AreNotEqual(pending.Verifier, q["code_challenge"]);
    }

    [TestMethod(DisplayName = "メンションと投稿: 新しいメンションを会話に足して返事待ちにし、額を付け、間隔の下限を守る")]
    public async Task FetchMentions()
    {
        var store = Helpers.FreshStore();
        Connect(store, Now, a => a with { LastMentionId = "m1" });
        var x = new FakeX(_ => FakeX.Json(Mentions));
        Assert.AreEqual(1, await X.FetchMentions(store, store.Config(), Now, Env, x.Client));
        Assert.Contains("since_id=m1", x.Calls[0].Url);
        var p = X.PendingConversations(store)[0];
        Assert.AreEqual("m2", p.Id);
        Assert.AreSequenceEqual(new[] { "m2" }, p.Pending);
        Assert.AreEqual("m2", Acct(store).LastMentionId);
        Assert.AreEqual(0.005, store.Budget(Time.LocalDay(Now)).XUsd ?? 0, 0.001);
        // 60 分空くまでは読まない
        Assert.AreEqual(0, await X.FetchMentions(store, store.Config(), Now.AddMilliseconds(60_000), Env, x.Client));
        Assert.HasCount(1, x.Calls);
    }

    [TestMethod(DisplayName = "メンションと投稿: 401 ならトークンを更新して 1 回だけやり直す")]
    public async Task RefreshOn401()
    {
        var store = Helpers.FreshStore();
        Connect(store, Now);
        var first = true;
        var x = new FakeX(r =>
        {
            if (r.Url.EndsWith("/oauth2/token", StringComparison.Ordinal))
                return FakeX.Json("""{"access_token":"at2","refresh_token":"rt2","expires_in":7200}""");
            if (first)
            {
                first = false;
                return FakeX.Text("unauthorized", 401);
            }
            return FakeX.Json("""{"data":{"id":"p1"}}""");
        });
        await X.PostToX(store, "こんにちは", Now, null, Env, x.Client);
        Assert.AreEqual("at2", Acct(store).AccessToken);
        Assert.AreSequenceEqual(
            new[] { "tweets", "oauth2/token", "tweets" },
            x.Calls.Select(c => c.Url.Replace("https://api.x.com/2/", "", StringComparison.Ordinal)).ToList());
        Assert.AreEqual(1, store.Budget(Time.LocalDay(Now)).XPosts);
    }

    [TestMethod(DisplayName = "メンションと投稿: 投稿の数の上限で止める")]
    public void PostLimit()
    {
        var store = Helpers.FreshStore();
        Connect(store, Now);
        Assert.IsTrue(X.CanPost(store, store.Config(), Now));
        store.SaveBudget(new Budget { Day = Time.LocalDay(Now), SpentUsd = 0, InputTokens = 0, OutputTokens = 0, XPosts = 2 });
        Assert.IsFalse(X.CanPost(store, store.Config(), Now));
    }

    [TestMethod(DisplayName = "歩みの中の X: メンションを読み、頭が返すと決めたものだけ返信し、会話から生まれた問いは個性に(歩みとは別の係)")]
    [Ignore("guard・blockers・prompts・news 待ち (歩みの部分は取りまとめ役が)")]
    public async Task CheckMentionsReplies()
    {
        var store = Helpers.FreshStore("a");
        Connect(store, Now);
        var x = new FakeX(r =>
        {
            if (r.Url.Contains("/mentions", StringComparison.Ordinal)) return FakeX.Json(Mentions);
            if (r.Url.EndsWith("/tweets", StringComparison.Ordinal) && r.Method == "POST") return FakeX.Json("""{"data":{"id":"r1"}}""");
            return FakeX.Text("nf", 404);
        });
        var head = new FakeHead(new()
        {
            ["converse"] = req =>
            {
                Assert.Contains("<visitor id=\"m2\" from=\"@someone\">", req.Prompt);
                return Json.Obj("""
                    {
                      "replies": [
                        { "mention_id": "m2", "reply": true, "text": "人ではまだ見つかっていません。似た現象はあります", "why": "教えたい" }
                      ],
                      "new_questions": [
                        { "text": "人の初夜効果と片半球睡眠", "theme": "睡眠", "track": "owner", "interest": 1, "importance": 1, "feasibility": 1 }
                      ]
                    }
                    """);
            },
        });
        var r = await Converse.CheckMentions(new CheckMentionsContext
        {
            Store = store,
            Head = head,
            Now = () => Now,
            Env = Env,
            Http = x.Client,
            Notify = _ => Task.CompletedTask,
        });
        Assert.IsNotNull(r);
        Assert.AreEqual(1, r.Fetched);
        Assert.AreSequenceEqual(new[] { "人ではまだ見つかっていません。似た現象はあります" }, r.Replied);
        var reply = x.Calls.First(c => c.Url.EndsWith("/tweets", StringComparison.Ordinal));
        JsonEqual("""{"text":"人ではまだ見つかっていません。似た現象はあります","reply":{"in_reply_to_tweet_id":"m2"}}""", reply.Body);
        Assert.IsEmpty(X.PendingConversations(store));
        Assert.AreSequenceEqual(new[] { false, true }, store.Conversations()[0].Messages.Select(m => m.ByAshi).ToList());
        Assert.AreEqual("self", store.Questions().First(q => q.Text.StartsWith("人の初夜効果", StringComparison.Ordinal)).Track);
        Assert.AreEqual(1, store.Budget(Time.LocalDay(Now)).XReplies);
    }

    [TestMethod(DisplayName = "いま投稿させる: 初めてなら自己紹介を頼み、投稿して足どりに残す")]
    [Ignore("guard・prompts 待ち")]
    public async Task PostNowFirst()
    {
        var store = Helpers.FreshStore();
        Connect(store, Now);
        var x = new FakeX(_ => FakeX.Json("""{"data":{"id":"first"}}"""));
        var head = new FakeHead(new()
        {
            ["post"] = req =>
            {
                Assert.Contains("初めての投稿", req.Prompt);
                Assert.Contains("思わず答えたくなる", req.Prompt);
                return Json.Obj("""{"text":"はじめまして、あしです🌱 みんなは最近なにを調べた?","why":"自己紹介"}""");
            },
        });
        var r = await PostNow.Run(new PostNowContext { Store = store, Head = head, Now = () => Now, Env = Env, Http = x.Client });
        Assert.AreEqual(new PostNowResult("はじめまして、あしです🌱 みんなは最近なにを調べた?", "first"), r);
        JsonEqual(Json.Stringify(new JsonObject { ["text"] = r.Text }), x.Calls[0].Body);
        var log = store.RecentLog(1)[0];
        Assert.AreEqual("posted", log.Event);
        Assert.IsNotNull(log["first"]);
        Assert.IsTrue(log["first"]!.GetValue<bool>());

        // 2 回目からは自己紹介ではない
        var head2 = new FakeHead(new()
        {
            ["post"] = req =>
            {
                Assert.DoesNotContain("初めての投稿", req.Prompt);
                return Json.Obj("""{"text":"二つ目","why":"w"}""");
            },
        });
        await PostNow.Run(new PostNowContext { Store = store, Head = head2, Now = () => Now, Env = Env, Http = x.Client });
    }

    [TestMethod(DisplayName = "URL 入りの投稿は 0.2 ドルで数える")]
    public async Task UrlPostCost()
    {
        var store = Helpers.FreshStore();
        Connect(store, Now);
        var x = new FakeX(_ => FakeX.Json("""{"data":{"id":"u"}}"""));
        await X.PostToX(store, "出典 https://example.com", Now, null, Env, x.Client);
        Assert.AreEqual(0.2, store.Budget(Time.LocalDay(Now)).XUsd ?? 0, 0.001);
    }

    private static string Line(JsonObject? over = null)
    {
        var payload = new JsonObject
        {
            ["id"] = "2103300000000000000",
            ["text"] = "@DoanyBot 仕事に入る派!",
            ["author_id"] = "u9",
            ["conversation_id"] = "2103299957017154012",
            ["in_reply_to_tweet_id"] = "2103299957017154012",
        };
        if (over is not null)
            foreach (var (k, v) in over.ToList()) payload[k] = v?.DeepClone();
        return Json.Stringify(new JsonObject
        {
            ["data"] = new JsonObject
            {
                ["event_type"] = "post.reply.create",
                ["payload"] = payload,
                ["includes"] = new JsonObject { ["users"] = new JsonArray(new JsonObject { ["id"] = "u9", ["username"] = "5yuim" }) },
            },
        });
    }

    [TestMethod(DisplayName = "X Activity API のストリーム: 届いた返信を会話に足して返事待ちにし、lastMentionId を進め、重複と自分の投稿は足さない")]
    public void AcceptStreamEvent()
    {
        var store = Helpers.FreshStore();
        Connect(store, Now, a => a with { LastMentionId = "1629119896885022721" });
        Assert.IsTrue(XStream.AcceptStreamEvent(store, Line(), Now));
        var p = X.PendingConversations(store)[0];
        Assert.AreEqual("2103299957017154012", p.Id);
        Assert.AreSequenceEqual(new[] { "2103300000000000000" }, p.Pending);
        var m = store.Conversations()[0].Messages[0];
        Assert.AreEqual("5yuim", m.Username);
        Assert.AreEqual("2103299957017154012", m.ReplyTo);
        Assert.AreEqual("2103300000000000000", Acct(store).LastMentionId);
        Assert.IsFalse(XStream.AcceptStreamEvent(store, Line(), Now));
        Assert.IsFalse(XStream.AcceptStreamEvent(store,
            Line(new JsonObject { ["id"] = "2103300000000000001", ["author_id"] = "ashi-id" }), Now));
        Assert.IsFalse(XStream.AcceptStreamEvent(store, "not json", Now));
        Assert.IsFalse(XStream.AcceptStreamEvent(store,
            """{"data":{"event_type":"like.create","payload":{"id":"1","text":"x"}}}""", Now));
        // X は届いたイベントごとに数えるので、重複して届いた分も払う (最初の 1 件 + 重複の 1 件)
        Assert.AreEqual(0.01, store.Budget(Time.LocalDay(Now)).XUsd ?? 0, 0.001);
    }

    [TestMethod(DisplayName = "X Activity API のストリーム: 購読が無いものだけ作る(Ashi の利用者トークンで)")]
    public async Task EnsureSubscriptions()
    {
        var store = Helpers.FreshStore();
        Connect(store, Now);
        var x = new FakeX(r => r.Method == "GET"
            ? FakeX.Json("""{"data":[{"event_type":"post.mention.create","filter":{"user_id":"ashi-id"}}]}""")
            : FakeX.Json("""{"data":{"subscription_id":"s"}}"""));
        string? EnvWithBearer(string k) => k == "X_BEARER_TOKEN" ? "app" : Env(k);
        Assert.AreSequenceEqual(new[] { "post.reply.create" }, await XStream.EnsureSubscriptions(store, Now, EnvWithBearer, x.Client));
        // 一覧はアプリの鍵、作るのは利用者トークン
        Assert.AreEqual("Bearer app", x.Calls.First(c => c.Method == "GET").Authorization);
        var post = x.Calls.First(c => c.Method == "POST");
        JsonEqual("""{"event_type":"post.reply.create","filter":{"user_id":"ashi-id"},"tag":"ashi"}""", post.Body);
        Assert.AreEqual("Bearer at", post.Authorization);
    }

    [TestMethod(DisplayName = "X Activity API のストリーム: ストリームを行ごとに読み、keep-alive の空行は飛ばす。張れなければ status を返す")]
    public async Task ReadStream()
    {
        var seen = new List<string>();
        var ok = new FakeX(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new ChunkedStream("{\"a\":1}\n\r\n{\"b\"", ":2}\n")),
        });
        string? Bearer(string k) => k == "X_BEARER_TOKEN" ? "b" : null;
        Assert.AreEqual(new StreamResult(true, 200), await XStream.ReadStream(seen.Add, CancellationToken.None, Bearer, ok.Client));
        Assert.AreSequenceEqual(new[] { """{"a":1}""", """{"b":2}""" }, seen);
        var denied = new FakeX(_ => FakeX.Text("no", 403));
        Assert.AreEqual(new StreamResult(false, 403), await XStream.ReadStream(_ => { }, CancellationToken.None, Bearer, denied.Client));
        Assert.AreEqual(new StreamResult(false, 0), await XStream.ReadStream(_ => { }, CancellationToken.None, _ => null, denied.Client));
    }

    [TestMethod(DisplayName = "見に行けても、ストリームの弾かれは片づけない")]
    [Ignore("blockers 待ち")]
    public async Task StreamBlockerStays()
    {
        var store = Helpers.FreshStore();
        Connect(store, Now);
        await Blockers.RaiseBlocker(store, "x", new Blockage { Key = "x:stream", Title = "s", Remedy = "r" }, Now, _ => Task.CompletedTask);
        await Blockers.RaiseBlocker(store, "x", new Blockage { Key = "x:auth", Title = "a", Remedy = "r" }, Now, _ => Task.CompletedTask);
        var x = new FakeX(_ => FakeX.Json("""{"meta":{}}"""));
        await Converse.CheckMentions(new CheckMentionsContext
        {
            Store = store,
            Head = new FakeHead([]),
            Now = () => Now,
            Env = Env,
            Http = x.Client,
            Notify = _ => Task.CompletedTask,
        });
        Assert.AreSequenceEqual(new[] { "x:stream" }, Blockers.OpenBlockers(store).Select(b => b.Key).ToList());
    }

    [TestMethod(DisplayName = "Ashi の改善案(X)への対応: looksUnrelated: リンクと宛先を除いてほぼ何も残らない返信")]
    public void LooksUnrelated()
    {
        Assert.IsTrue(X.LooksUnrelated("@DoanyBot https://t.co/abc"));
        Assert.IsTrue(X.LooksUnrelated("@DoanyBot 見て! https://t.co/abc"));
        Assert.IsFalse(X.LooksUnrelated("@DoanyBot この論文が詳しいよ https://t.co/abc"));
        Assert.IsFalse(X.LooksUnrelated("@DoanyBot 仕事に入る派!"));
    }

    [TestMethod(DisplayName = "Ashi の改善案(X)への対応: リンクだけの返信は頭を呼ばずに返さないと決め、確かめずに言ったことは確かめる問いにする")]
    [Ignore("guard・blockers・prompts・news 待ち")]
    public async Task JunkAndUnverified()
    {
        var store = Helpers.FreshStore();
        Connect(store, Now);
        var x = new FakeX(r =>
        {
            if (r.Url.Contains("/mentions", StringComparison.Ordinal))
                return FakeX.Json("""
                    {
                      "data": [
                        { "id": "j1", "text": "@DoanyBot https://spam.example/x", "author_id": "s", "conversation_id": "j1" },
                        { "id": "m9", "text": "@DoanyBot 通勤中のメールってどうなの?", "author_id": "u1", "conversation_id": "m9" }
                      ],
                      "includes": { "users": [{ "id": "s", "username": "spam" }, { "id": "u1", "username": "5yuim" }] },
                      "meta": { "newest_id": "m9" }
                    }
                    """);
            if (r.Method == "POST") return FakeX.Json("""{"data":{"id":"r9"}}""");
            return FakeX.Text("nf", 404);
        });
        var head = new FakeHead(new()
        {
            ["converse"] = req =>
            {
                Assert.DoesNotContain("spam.example", req.Prompt);
                return Json.Obj("""
                    {
                      "replies": [
                        {
                          "mention_id": "m9",
                          "reply": true,
                          "text": "たしか GE の 1960 年代の研究で、会議の後の作業が…だったはず",
                          "why": "話を続けたい",
                          "unverified": ["GE の 1960 年代の研究で、会議の後の作業時間が長かった"]
                        }
                      ],
                      "new_questions": []
                    }
                    """);
            },
        });
        await Converse.CheckMentions(new CheckMentionsContext
        {
            Store = store,
            Head = head,
            Now = () => Now,
            Env = Env,
            Http = x.Client,
            Notify = _ => Task.CompletedTask,
        });
        Assert.HasCount(1, head.Calls);
        Assert.IsEmpty(X.PendingConversations(store));
        var check = store.Questions().FirstOrDefault(q => q.Text.Contains("GE の 1960 年代", StringComparison.Ordinal));
        Assert.IsNotNull(check);
        Assert.AreEqual("self", check.Track);
        Assert.IsNotNull(check.Origin);
        Assert.AreEqual("m9", check.Origin.ConversationId);
        Assert.AreEqual("r9", check.Origin.ReplyId);
        Assert.AreEqual("5yuim", check.Origin.Username);
        Assert.AreEqual("GE の 1960 年代の研究で、会議の後の作業時間が長かった", check.Origin.Claim);
    }
}
