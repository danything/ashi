using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.XTest;

namespace Ashi.Tests;

/// <summary>tests/x.test.ts のうち、step を通す部分</summary>
[TestClass]
public sealed class XWalkTests
{
    private static readonly DateTimeOffset Now = Date("2026-09-25T12:00:00");

    private const string Mentions = """
        {"data":[{"id":"m2","text":"@DoaRetail 片半球睡眠って人にもある?","author_id":"u1","conversation_id":"m2","created_at":"2026-09-25T02:00:00Z"}],
         "includes":{"users":[{"id":"u1","username":"someone"}]},"meta":{"newest_id":"m2"}}
        """;

    private static JsonNode J(string json) => JsonNode.Parse(json)!;

    private static FakeHead Head(params (string Task, Func<ThinkRequest, JsonNode> Reply)[] rs) =>
        new(rs.ToDictionary(r => r.Task, r => r.Reply));

    private static Task<StepOutcome> Step(Store store, IHead head, FakeX? x = null, Func<string, Task>? notify = null) =>
        Walking.Step(new WalkLegs
        {
            Store = store,
            Head = head,
            Tools = [],
            Now = () => Now,
            Rng = () => 0.99,
            Env = x is null ? null : Env,
            Net = x is null ? null : new GetDeps { Handler = x },
            Notify = notify,
        });

    private static Question Promise(string username, string claim, Func<Question, Question>? over = null)
    {
        var q = Helpers.Q(x => x with
        {
            Track = "self",
            Text = "「GE の研究」は本当か",
            Origin = new QuestionOrigin { ConversationId = "m9", ReplyId = "r9", Username = username, Claim = claim },
        });
        return over is null ? q : over(q);
    }

    [TestMethod(DisplayName = "歩みの中の X: メンションを読み、頭が返すと決めたものだけ返信し、会話から生まれた問いは個性に(歩みとは別の係) (歩みはメンションを読まない、の部分)")]
    public async Task WalkDoesNotReadMentions()
    {
        var store = Helpers.FreshStore("a");
        Connect(store, Now);
        var x = new FakeX(r =>
        {
            if (r.Url.Contains("/mentions", StringComparison.Ordinal)) return FakeX.Json(Mentions);
            if (r.Url.EndsWith("/tweets", StringComparison.Ordinal) && r.Method == "POST") return FakeX.Json("""{"data":{"id":"r1"}}""");
            return FakeX.Text("nf", 404);
        });
        var head = Head(("converse", _ => J("""
            {"replies":[{"mention_id":"m2","reply":true,"text":"人ではまだ見つかっていません。似た現象はあります","why":"教えたい"}],
             "new_questions":[{"text":"人の初夜効果と片半球睡眠","theme":"睡眠","track":"owner","interest":1,"importance":1,"feasibility":1}]}
            """)));
        await Converse.CheckMentions(new CheckMentionsContext
        {
            Store = store,
            Head = head,
            Now = () => Now,
            Env = Env,
            Http = x.Client,
            Notify = _ => Task.CompletedTask,
        });
        // 返信までの確かめは XTests.CheckMentionsReplies に写してある
        Assert.AreEqual(1, store.Budget(Time.LocalDay(Now)).XReplies);

        // 歩みはメンションを読まない
        var walkHits = x.Calls.Count;
        store.SaveWalk(store.Walk() with { SleepingUntil = null });
        await Step(store, Head(("explore", _ => Helpers.Explore())), x);
        Assert.HasCount(walkHits, x.Calls);
    }

    [TestMethod(DisplayName = "歩みの中の X: 内省で出た投稿を上限の中で投稿する。長すぎる文は投稿しない")]
    public async Task ReflectPosts()
    {
        var store = Helpers.FreshStore("a");
        Connect(store, Now);
        store.SaveWalk(store.Walk() with { Steps = 4 });
        var x = new FakeX(r => r.Url.Contains("/mentions", StringComparison.Ordinal)
            ? FakeX.Json("""{"meta":{}}""")
            : FakeX.Json("""{"data":{"id":"p9"}}"""));
        FakeHead Reflect(string text) => Head(
            ("explore", _ => Helpers.Explore()),
            ("reflect", req =>
            {
                Assert.Contains("posts に 1 件まで", req.Prompt);
                return new JsonObject
                {
                    ["diary"] = "d",
                    ["self"] = "私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。",
                    ["next_steps"] = new JsonArray(),
                    ["bridge_ideas"] = new JsonArray(),
                    ["proposals"] = new JsonArray(),
                    ["posts"] = new JsonArray(new JsonObject { ["text"] = text, ["why"] = "w" }),
                };
            }
        ));
        await Step(store, Reflect("算額の遺題って、問いが問いを呼ぶ仕組みだった"), x);
        Assert.HasCount(1, x.Calls.Where(c => c.Url.EndsWith("/tweets", StringComparison.Ordinal)));
        Assert.AreEqual("算額の遺題って、問いが問いを呼ぶ仕組みだった", store.RecentLog(5).First(e => e.Event == "reflected")["posted"].S());

        store.SaveWalk(store.Walk() with { SleepingUntil = null, Steps = 9, LastReflectStep = 4 });
        await Step(store, Reflect(new string('あ', 141)), x);
        Assert.HasCount(1, x.Calls.Where(c => c.Url.EndsWith("/tweets", StringComparison.Ordinal)));
    }

    [TestMethod(DisplayName = "歩みの中の X: X がつながっていなければ読みにも書きにも行かない")]
    public async Task NotConnected()
    {
        var store = Helpers.FreshStore("a");
        var x = new FakeX(_ => FakeX.Json("{}"));
        await Step(store, Head(("explore", _ => Helpers.Explore())), x);
        Assert.IsEmpty(x.Calls);
    }

    [TestMethod(DisplayName = "Ashi の改善案(X)への対応: 確かめる問いを歩いて違っていたら、その返信に続けて訂正する")]
    public async Task Correction()
    {
        var store = Helpers.FreshStore();
        Connect(store, Now);
        store.SaveQuestions([Promise("5yuim", "GE の研究")]);
        var x = new FakeX(_ => FakeX.Json("""{"data":{"id":"c1"}}"""));
        var head = Head(("explore", req =>
        {
            Assert.Contains("@5yuim さんに返信したとき", req.Prompt);
            return Helpers.Explore(new JsonObject { ["correction"] = "さっきの GE の話、確かめたら別の会社だった。ごめんね" });
        }
        ));
        await Step(store, head, x);
        var post = x.Calls.First(c => c.Method == "POST");
        JsonEqual("""{"text":"さっきの GE の話、確かめたら別の会社だった。ごめんね","reply":{"in_reply_to_tweet_id":"r9"}}""", post.Body);
        Assert.AreEqual("さっきの GE の話、確かめたら別の会社だった。ごめんね", store.RecentLog(3).First(e => e.Event == "walked")["corrected"].S());
        Assert.AreEqual(Time.Iso(Now), store.Questions()[0].RepliedAt);
    }

    [TestMethod(DisplayName = "Ashi の改善案(X)への対応: 長すぎて返せなかった訂正は、黙って捨てずにログに残す")]
    public async Task CorrectionTooLong()
    {
        var store = Helpers.FreshStore();
        Connect(store, Now);
        store.SaveQuestions([Promise("taro", "GE の研究")]);
        var x = new FakeX(_ => FakeX.Json("""{"data":{"id":"c1"}}"""));
        var longText = new string('あ', 141);
        await Step(store, Head(("explore", _ => Helpers.Explore(new JsonObject { ["correction"] = longText }))), x);
        Assert.IsEmpty(x.Calls.Where(c => c.Method == "POST"));
        var walked = store.RecentLog(3).First(e => e.Event == "walked");
        Assert.AreEqual("長すぎる(282 / 280)", walked["uncorrected"].S());
        Assert.AreEqual(longText, walked["correction"].S());
        Assert.IsNull(store.Questions()[0].RepliedAt);
    }

    [TestMethod(DisplayName = "Ashi の改善案(X)への対応: 内省で、X で返していない約束を見せ、reply_to なら元の会話へ返信する")]
    public async Task ReplyToPromise()
    {
        var store = Helpers.FreshStore("a");
        Connect(store, Now);
        store.SaveWalk(store.Walk() with { Steps = 4 });
        store.SaveQuestions([.. store.Questions(), Promise("taro", "GE の研究、調べて返す", q => q with { Id = "p1", Status = "answered" })]);
        var x = new FakeX(r => r.Url.Contains("/mentions", StringComparison.Ordinal)
            ? FakeX.Json("""{"meta":{}}""")
            : FakeX.Json("""{"data":{"id":"p9"}}"""));
        var head = Head(
            ("explore", _ => Helpers.Explore()),
            ("reflect", req =>
            {
                Assert.Contains("X で返していない約束", req.Prompt);
                Assert.Contains("- p1 @taro さんに", req.Prompt);
                Assert.Contains("足の記録で返したものだけ", req.Prompt);
                return J("""
                    {"diary":"d","self":"私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。",
                     "next_steps":[],"bridge_ideas":[],"proposals":[],
                     "posts":[{"text":"GE ではなかった","why":"w","reply_to":"p1"}]}
                    """);
            }
        ));
        await Step(store, head, x);
        var post = x.Calls.First(c => c.Url.EndsWith("/tweets", StringComparison.Ordinal));
        JsonEqual("""{"text":"GE ではなかった","reply":{"in_reply_to_tweet_id":"r9"}}""", post.Body);
        var reflected = store.RecentLog(5).First(e => e.Event == "reflected");
        Assert.AreEqual("GE ではなかった", reflected["replied"].S());
        Assert.IsFalse(reflected.Raw.ContainsKey("posted"));
        Assert.AreEqual(Time.Iso(Now), store.Questions().First(q => q.Id == "p1").RepliedAt);
    }

    [TestMethod(DisplayName = "Ashi の改善案(X)への対応: 頭が歩いていて知らせた弾かれは、画面には出すが通知はしない")]
    public async Task ReportedBlockNoNotify()
    {
        var store = Helpers.FreshStore("a");
        var sent = new List<string>();
        var head = Head(("explore", _ => Helpers.Explore(new JsonObject
        {
            ["blocked"] = J("""[{"target":"労働判例","reason":"有料誌","needed":"購読"}]"""),
        })));
        await Step(store, head, notify: t => { sent.Add(t); return Task.CompletedTask; });
        Assert.IsEmpty(sent);
        Assert.IsTrue(store.Blockers().ContainsKey("report:労働判例"));
    }
}

internal static class XWalkTestsExt
{
    /// <summary>ログの項目を文字列で (無ければ null)</summary>
    public static string? S(this JsonNode? n) => n?.GetValue<string>();
}
