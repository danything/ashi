using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.XTest;

namespace Ashi.Tests;

/// <summary>
/// 持ち主との対話 (legs/chat.ts)。tests/style.test.ts・proposals-1010・proposals-1110-c のうち chat を直接呼ぶ部分
/// (内省まで歩く部分は取りまとめ役が)
/// </summary>
[TestClass]
public sealed class ChatTests
{
    private const string Waiting = "guard・style・prompts・blockers・feeds・news・walk 待ち";

    private static Task<ChatResult> Talk(Store store, FakeHead head, DateTimeOffset now, string message) =>
        Chat.Talk(new ChatContext { Store = store, Head = head, Tools = [], Now = () => now }, "持ち主", [], message);

    // ---- style.test.ts ----

    private static readonly DateTimeOffset Now1010 = Date("2026-10-10T03:00:00Z");

    [TestMethod(DisplayName = "持ち主との対話の書き方: リンタに当たった返事は中身を変えずに 1 回書き直し、指摘された言い回しと頼まれた改善案を積む")]
    [Ignore(Waiting)]
    public async Task RewriteOnLint()
    {
        var store = Helpers.FreshStore();
        var head = new FakeHead(new()
        {
            ["chat"] = req =>
            {
                Assert.Contains("平文で書く", req.Prompt);
                Assert.Contains("「聞かせてください」", req.Prompt);
                return Json.Obj("""
                    {
                      "reply": "大事な答えだと思います。中身はこうです。",
                      "new_questions": [],
                      "crawl": [],
                      "flagged_phrases": ["一段正確に"],
                      "proposals": [{ "title": "会話の返事を平文に", "why": "見出しが多い", "idea": "型を変える" }]
                    }
                    """);
            },
            ["chat-rewrite"] = req =>
            {
                Assert.Contains("冒頭の文で", req.Prompt);
                return new JsonObject { ["reply"] = "中身はこうです。" };
            },
        });
        var r = await Talk(store, head, Now1010, "Claude っぽい言い回し減らせない?一段正確にってやつ");
        Assert.AreEqual("中身はこうです。", r.Reply);
        Assert.AreSequenceEqual(new[] { "chat", "chat-rewrite" }, head.Calls.Select(c => c.Task).ToList());
        var c = store.RecentChats(1)[0];
        Assert.AreEqual("中身はこうです。", c.Reply);
        Assert.IsTrue(c.Rewritten);
        Assert.Contains("一段正確に", Style.PhraseLedger(store).Select(p => p.Text).ToList());
        Assert.AreSequenceEqual(new[] { "会話の返事を平文に" }, store.Proposals().Select(p => p.Title).ToList());
    }

    [TestMethod(DisplayName = "持ち主との対話の書き方: 当たらなければ書き直さない")]
    [Ignore(Waiting)]
    public async Task NoRewrite()
    {
        var store = Helpers.FreshStore();
        var head = new FakeHead(new()
        {
            ["chat"] = _ => Json.Obj("""{ "reply": "晴れです。", "new_questions": [], "crawl": [] }"""),
        });
        await Talk(store, head, Now1010, "天気は");
        Assert.AreSequenceEqual(new[] { "chat" }, head.Calls.Select(c => c.Task).ToList());
    }

    // ---- proposals-1010.test.ts ----

    [TestMethod(DisplayName = "「足します」と言ったのにどの欄にも積んでいない返事は、言い直させる")]
    [Ignore(Waiting)]
    public async Task UnbackedRewritten()
    {
        var store = Helpers.FreshStore();
        var head = new FakeHead(new()
        {
            ["chat"] = _ => Json.Obj("""{ "reply": "一覧に足します。", "new_questions": [], "crawl": [] }"""),
            ["chat-rewrite"] = req =>
            {
                Assert.Contains("どの欄にも何も積んでいない", req.Prompt);
                return new JsonObject { ["reply"] = "一覧には足せていません。" };
            },
        });
        var r = await Talk(store, head, Now1010, "直すことに追加して");
        Assert.AreEqual("一覧には足せていません。", r.Reply);
    }

    // ---- proposals-1110-c.test.ts ----

    private static readonly DateTimeOffset Now1110 = Date("2026-11-10T12:00:00");

    private static string At(string local) => Time.Iso(Date(local));

    private static JsonObject ChatAnswer(JsonObject? over = null)
    {
        var o = Json.Obj("""
            { "reply": "先に訂正です", "stances": [], "unverified": [], "delivered_corrections": [], "new_questions": [], "crawl": [] }
            """);
        if (over is not null)
            foreach (var (k, v) in over.ToList()) o[k] = v?.DeepClone();
        return o;
    }

    [TestMethod(DisplayName = "持ち主に渡すものの台帳に、渡した印を付ける(P7・P8・P11): 対話で渡したものは消さずに印を付け、次の対話には出さない")]
    [Ignore(Waiting)]
    public async Task MarkDeliveredInChat()
    {
        var store = Helpers.FreshStore("a");
        // deliveredAt の無い古い形は、まだ渡していないものとして読む
        store.SaveWalk(store.Walk() with
        {
            OwnerCorrections =
            [
                new OwnerCorrection { Id = "c1", Text = "追試で再現しなかったと言い損ねた", At = At("2026-11-01T09:00:00") },
                new OwnerCorrection { Id = "c2", Text = "別の件は来週に確かめる", At = At("2026-11-02T09:00:00") },
            ],
        });
        // 台帳に無い ID を申告しても、何も起きない
        var head = new FakeHead(new()
        {
            ["chat"] = _ => ChatAnswer(new JsonObject { ["delivered_corrections"] = new JsonArray("c1", "zzzz") }),
        });
        await Talk(store, head, Now1110, "やあ");
        Assert.Contains("[c1]", head.Calls[0].Prompt);
        Assert.Contains("[c2]", head.Calls[0].Prompt);
        var ledger = store.Walk().OwnerCorrections ?? [];
        Assert.HasCount(2, ledger);
        Assert.AreEqual(Time.Iso(Now1110), ledger.First(c => c.Id == "c1").DeliveredAt);
        Assert.IsNull(ledger.First(c => c.Id == "c2").DeliveredAt);
        Assert.AreSequenceEqual(new[] { "c2" }, Guard.PendingCorrections(ledger).Select(c => c.Id).ToList());
        var log = store.RecentLog(5).First(e => e.Event == "chat");
        Assert.IsTrue(JsonNode.DeepEquals(new JsonArray("c1"), log["delivered"]));

        var next = new FakeHead(new() { ["chat"] = _ => ChatAnswer() });
        await Talk(store, next, Now1110, "続き");
        Assert.DoesNotContain("[c1]", next.Calls[0].Prompt);
        Assert.Contains("[c2]", next.Calls[0].Prompt);
    }

    [TestMethod(DisplayName = "持ち主に渡すものの台帳に、渡した印を付ける(P7・P8・P11): 返事が空だったら、申告があっても渡したことにしない")]
    [Ignore(Waiting)]
    public async Task EmptyReplyDeliversNothing()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with
        {
            OwnerCorrections = [new OwnerCorrection { Id = "c1", Text = "言い損ねたこと", At = At("2026-11-01T09:00:00") }],
        });
        var head = new FakeHead(new()
        {
            ["chat"] = _ => ChatAnswer(new JsonObject { ["reply"] = "", ["delivered_corrections"] = new JsonArray("c1") }),
        });
        await Talk(store, head, Now1110, "やあ");
        Assert.IsNull(store.Walk().OwnerCorrections?[0].DeliveredAt);
    }

    [TestMethod(DisplayName = "空の話しかけは断る")]
    public async Task RefusesEmpty()
    {
        var store = Helpers.FreshStore();
        await Assert.ThrowsExactlyAsync<ChatRefusedException>(() => Talk(store, new FakeHead([]), Now1110, "  \u3000 "));
        Assert.IsNull(Chat.ChatInFlight("持ち主"));
    }
}
