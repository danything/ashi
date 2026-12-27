using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.WalkTestsCKit;

namespace Ashi.Tests;

/// <summary>tests/proposals-1110-c.test.ts のうち、step を通す部分 (guard は Proposals1110CGuardTests、chat は ChatTests)</summary>
[TestClass]
public sealed class Proposals1110CWalkTests
{
    private static readonly DateTimeOffset Now = Date("2026-11-10T12:00:00");

    private static JsonObject ReflectAnswer(JsonObject? over = null) => With(Json.Obj("""
        { "diary": "d", "self": "私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。", "next_steps": [], "bridge_ideas": [], "proposals": [], "posts": [], "merges": [], "themes": [], "owner_corrections": [] }
        """), over);

    /// <summary>1 歩歩いて内省まで進め、内省に渡したプロンプトを返す</summary>
    private static async Task<string> ReflectOnce(Store store, JsonObject? over = null)
    {
        var w = store.Walk();
        // 前の歩みの休みは起こしておく (同じ時刻で続けて内省させるため)
        store.SaveWalk(w with { Steps = w.LastReflectStep + 4, SleepingUntil = null });
        var head = new FakeHead(new()
        {
            // 持ち主との対話が増えていたら、地図の書き直しが先に来る
            ["profile"] = _ => Json.Obj("""{ "owner": "# 持ち主の興味の地図", "new_questions": [] }"""),
            ["explore"] = _ => Helpers.Explore(),
            ["reflect"] = _ => ReflectAnswer(over),
        });
        await Step(store, head, Now, 0.99);
        var prompt = head.Calls.FirstOrDefault(c => c.Task == "reflect")?.Prompt;
        Assert.IsNotNull(prompt);
        return prompt;
    }

    private static JsonObject ChatAnswer(JsonObject? over = null) => With(Json.Obj("""
        { "reply": "先に訂正です", "stances": [], "unverified": [], "delivered_corrections": [], "new_questions": [], "crawl": [] }
        """), over);

    private const string P7 = "持ち主に渡すものの台帳に、渡した印を付ける(P7・P8・P11): ";

    [TestMethod(DisplayName = P7 + "内省に、まだ渡していないもの・渡したもの・対話があったかを見せ、見せた「渡したもの」を落とす")]
    public async Task ReflectShowsHandoffs()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with
        {
            LastSelf = new LastSelf { At = At("2026-11-08T12:00:00"), Result = "unchanged", Declared = 0 },
            OwnerCorrections =
            [
                new OwnerCorrection { Id = "d1", Text = "ブドウ糖の研究は追試で再現しなかった", At = At("2026-11-02T09:00:00") },
                new OwnerCorrection { Id = "p1", Text = "締め切りの数え方を言い間違えた", At = At("2026-11-03T09:00:00") },
                new OwnerCorrection { Id = "a1", Text = "聞かれた件は合っていた", At = At("2026-11-04T09:00:00"), Kind = "answer" },
            ],
        });
        // 前回の内省より前の対話は数えない
        store.AppendChat(new ChatEntry { At = At("2026-11-07T10:00:00"), By = "持ち主", Question = "前の話", Reply = "前の返事", Usd = 0 });
        var talkedAt = Date("2026-11-09T10:30:00");
        await Chat.Talk(new ChatContext
        {
            Store = store,
            Head = new FakeHead(new() { ["chat"] = _ => ChatAnswer(new JsonObject { ["delivered_corrections"] = new JsonArray("d1") }) }),
            Tools = [],
            Now = () => talkedAt,
        }, "持ち主", [], "こんにちは");

        var prompt = await ReflectOnce(store, new JsonObject
        {
            // 渡したばかりのことを書き直しても、積み直さない
            ["owner_corrections"] = new JsonArray("ブドウ糖の研究は追試で再現しなかった。", "歩数の上限を持ち主に見直してもらいたい"),
        });
        Assert.Contains("持ち主に渡すものの台帳", prompt);
        Assert.Contains("前回の内省の後、持ち主との対話は 1 回あった(最後は 11-09 10:30)。", prompt);
        Assert.Contains("まだ渡していないもの(2 本。日付は台帳に置いた日):", prompt);
        Assert.Contains("- 11-03 [p1] 締め切りの数え方を言い間違えた", prompt);
        Assert.Contains("- 11-04 [a1] (確かめた答え)聞かれた件は合っていた", prompt);
        Assert.Contains("前回の内省の後に渡したもの(1 本。", prompt);
        Assert.Contains("- 11-09 [d1] ブドウ糖の研究は追試で再現しなかった", prompt);
        // 出し方の設定 (既定は relevant) も伝える。対話があっても渡っていないことがある
        Assert.Contains("関係するとき・持ち主が訂正を聞きたいと言ったときに伝える", prompt);

        var ledger = store.Walk().OwnerCorrections ?? [];
        Assert.DoesNotContain("d1", ledger.Select(c => c.Id).ToList());
        Assert.AreSequenceEqual(
            new[] { "締め切りの数え方を言い間違えた", "聞かれた件は合っていた", "歩数の上限を持ち主に見直してもらいたい" },
            ledger.Select(c => c.Text).ToList());

        // 次の内省: 渡したものはもう出ない。対話が無かったことを言う
        var next = await ReflectOnce(store);
        Assert.Contains("前回の内省の後、持ち主との対話は無かった(渡す機会が無かった)。", next);
        Assert.Contains("まだ渡していないもの(3 本。", next);
        Assert.Contains("前回の内省の後に渡したもの(0 本。", next);
        Assert.DoesNotContain("[d1]", next);
    }

    [TestMethod(DisplayName = P7 + "まだ渡していないものは、10 本を超えても全部見せる(見えないものは取り下げられない)")]
    public async Task ReflectShowsAllPending()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with
        {
            OwnerCorrections = Enumerable.Range(0, 12).Select(i => new OwnerCorrection
            {
                Id = $"p{i:D2}",
                Text = Distinct(i),
                At = At($"2026-10-{27 + Math.Min(i, 4)}T09:00:00"),
            }).ToList(),
        });
        var prompt = await ReflectOnce(store);
        Assert.Contains("まだ渡していないもの(12 本。", prompt);
        Assert.Contains("[p00]", prompt);
        Assert.Contains("[p11]", prompt);
        Assert.DoesNotContain("ほかに古いものが", prompt);
    }

    [TestMethod(DisplayName = P7 + "渡すだけのことを owner_corrections に書いても歩く約束に数えない。次の一歩に書けば数える")]
    public async Task HandoffIsNotPromise()
    {
        var store = Helpers.FreshStore();
        store.SaveQuestions([
            Helpers.Q(x => x with { Id = "aaaa0001", Text = "植物は音を聞き分けるか", Theme = "植物", Interest = 1, Importance = 1, Feasibility = 1 }),
            Helpers.Q(x => x with { Id = "bbbb0002", Text = "砂丘はなぜ歌うのか", Theme = "砂" }),
            Helpers.Q(x => x with { Id = "cccc0003", Text = "潮の満ち引きで地面は動くか", Theme = "潮" }),
        ]);
        // 前回の内省で、ID を書かずに「渡す」と書いた次の一歩
        store.SaveWalk(store.Walk() with { Intentions = ["持ち主に答えを渡す"] });
        var prompt = await ReflectOnce(store, new JsonObject
        {
            ["owner_corrections"] = new JsonArray("[bbbb0002] の答えは持ち主に渡すだけでよい"),
            ["next_steps"] = new JsonArray("cccc0003 を歩く"),
        });
        Assert.Contains("足どりとは照合できない。持ち主に渡す約束なら、渡ったかは「持ち主に渡すものの台帳」で見る", prompt);
        Question By(string id) => store.Questions().First(x => x.Id == id);
        Assert.IsNull(By("bbbb0002").Promised);
        Assert.AreEqual(1, By("cccc0003").Promised);
        Assert.AreEqual("[bbbb0002] の答えは持ち主に渡すだけでよい", Guard.PendingCorrections(store.Walk().OwnerCorrections).First().Text);
    }

    // ---- P3 ----

    private static readonly Note[] Notes =
    [
        new Note { Id = "11111111", Title = "歩数の上限と休眠の仕組み", Theme = "t", QuestionId = "q", Summary = "1 日の歩数の上限に当たると足が休眠させる", CreatedAt = "" },
        new Note { Id = "22222222", Title = "ブドウ糖と自制心の追試", Theme = "t", QuestionId = "q", Summary = "自我消耗の追試は再現しなかった", CreatedAt = "" },
    ];
    private static readonly Dictionary<string, string> Bodies = new()
    {
        ["11111111"] = "足の記録を見て書いた。歩数の上限に当たると、次の日まで休眠する。",
        ["22222222"] = "出典: https://example.org/paper\n\n追試の結果を読んだ。\n\n## 読めた深さ\n- 要旨だけ",
    };
    private const string Walked = "私は 1 日の歩数の上限に当たると休眠する";
    private const string Read = "自我消耗の追試が再現しなかったことを経験として知っている";
    private const string Far = "相手の国の料理をまだ食べたことがない";

    private static Dialogue MakeDialogue(Func<Dialogue, Dialogue>? over = null)
    {
        var d = new Dialogue
        {
            At = At("2026-11-09T09:00:00"),
            Model = "fake",
            Field = "料理",
            Turns = [new DialogueTurn { By = "stranger", Text = "やあ" }, new DialogueTurn { By = "ashi", Text = "こんにちは" }],
            Added = [],
            Takeaway = "t",
        };
        return over is null ? d : over(d);
    }

    private static string DialoguesJson(Store store) =>
        string.Join("\n", store.RecentDialogues(1).Select(d => Json.Stringify(d, Json.Line.Dialogue)));

    [TestMethod(DisplayName = "自分について言った文に、一番近いノートを添える(P3): 内省では文ごとに近いノートを並べ、判定は頭に任せると言う")]
    public async Task ReflectShowsClaimNotes()
    {
        var store = Helpers.FreshStore("a");
        foreach (var n in Notes) store.AddNote(n, Bodies.GetValueOrDefault(n.Id) ?? "");
        store.AppendDialogue(MakeDialogue(d => d with { AboutSelf = [Walked, Read, Far] }));
        var before = DialoguesJson(store);
        var head = new FakeHead(new()
        {
            ["explore"] = _ => Helpers.Explore(),
            ["reflect"] = _ => ReflectAnswer(),
        });
        store.SaveWalk(store.Walk() with { Steps = 4 });
        await Step(store, head, Now, 0.99);
        var prompt = head.Calls.FirstOrDefault(c => c.Task == "reflect")?.Prompt ?? "";
        Assert.MatchesRegex(@"- 私は 1 日の歩数の上限に当たると休眠する → \[11111111\] 歩数の上限と休眠の仕組み\(出典の記載が無いノート、近さ 0\.\d\d\)", prompt);
        Assert.MatchesRegex(@"- 自我消耗の追試が再現しなかったことを経験として知っている → \[22222222\] ブドウ糖と自制心の追試\(外の出典を読んで書いたノート、近さ 0\.\d\d\)", prompt);
        Assert.Contains($"- {Far} → 根拠なし(近いノートも、近い自己記述の行も無い)", prompt);
        Assert.Contains("足は判定しない。あなたが読み分ける", prompt);
        // 頭は足さない (歩みと内省の 2 回だけ)。会話の記録も書き換えない
        Assert.AreSequenceEqual(new[] { "explore", "reflect" }, head.Calls.Select(c => c.Task).ToList());
        Assert.AreEqual(before, DialoguesJson(store));
    }

    [TestMethod(DisplayName = "自分の型の言葉を、全部の返事で数える(P12): 内省では、一つの返事に 2 つ以上・一つの会話に 2 回以上が分かるように並べる")]
    public async Task ReflectShowsPatternsByReply()
    {
        var store = Helpers.FreshStore("a");
        store.AppendDialogue(MakeDialogue(d => d with
        {
            Field = "数学",
            Patterns = [],
            PatternsByReply =
            [
                new ReplyPatterns { Reply = 3, Hits = [new WordCount { Word = "足し算", Count = 2 }, new WordCount { Word = "掛け算", Count = 1 }] },
            ],
        }));
        var prompt = await ReflectOnce(store);
        Assert.Contains(
            "返事ごとに出た自分の型の言葉(文字の一致だけで、言い換えた型は拾えない): 3 番目の返事に 足し算×2・掛け算×1(一つの返事に 3 回) ── 会話全体で 3 回(一つの会話に 2 回以上)",
            prompt);

        // 1 回だけなら括弧を付けない。この欄の無い前の会話には何も足さない
        var one = Helpers.FreshStore("a");
        one.AppendDialogue(MakeDialogue(d => d with
        {
            PatternsByReply = [new ReplyPatterns { Reply = 1, Hits = [new WordCount { Word = "寄り道", Count = 1 }] }],
        }));
        Assert.Contains("1 番目の返事に 寄り道×1 ── 会話全体で 1 回\n", await ReflectOnce(one));
        var old = Helpers.FreshStore("a");
        old.AppendDialogue(MakeDialogue());
        Assert.DoesNotContain("返事ごとに出た自分の型の言葉", await ReflectOnce(old));
    }
}
