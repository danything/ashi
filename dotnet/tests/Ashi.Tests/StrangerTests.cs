using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.XTest;

namespace Ashi.Tests;

/// <summary>
/// よそ者との対話 (legs/stranger.ts)。tests/stranger.test.ts・proposals-1010・1017・1110-a・1110-c・decisions-1111 の
/// うち、talkWithStranger・spotSentence・pickField・openByField を直接呼ぶ部分 (歩みを通す部分は取りまとめ役が)
/// </summary>
[TestClass]
public sealed class StrangerTests
{
    private const string Waiting = "guard・style・prompts 待ち";

    private static FakeHead Head(Dictionary<string, Func<ThinkRequest, JsonNode>> replies) => new(replies);

    private static FakeHead StrangerSays(string reply) => new(new() { ["stranger"] = _ => new JsonObject { ["reply"] = reply } });

    private static Task<StrangerTalk> Talk(Store store, FakeHead head, FakeHead stranger, int turns, DateTimeOffset now, Func<double> rng) =>
        Stranger.TalkWithStranger(new StrangerOptions { Store = store, Head = head, Stranger = stranger, Turns = turns, Now = now, Rng = rng });

    private static JsonObject Merge(string json, JsonObject? over)
    {
        var o = Json.Obj(json);
        if (over is not null)
            foreach (var (k, v) in over.ToList()) o[k] = v?.DeepClone();
        return o;
    }

    // ---- stranger.test.ts ----

    private static readonly DateTimeOffset Now0925 = Date("2026-09-25T12:00:00");

    /// <summary>相手と Ashi の、決まった答え (stranger.test.ts の pair)</summary>
    private static (FakeHead Stranger, FakeHead Head) PairHeads(JsonArray? newQuestions = null)
    {
        var stranger = Head(new()
        {
            ["stranger"] = req => new JsonObject
            {
                ["reply"] = req.Prompt.Contains("会話を始めて", StringComparison.Ordinal)
                    ? "アリの巣は、誰も設計図を持たないのに換気がうまくいくんです。なぜだと思います?"
                    : "私の分野では、全体を知る個体はいないと考えます。",
            },
        });
        var head = Head(new()
        {
            ["explore"] = _ => Helpers.Explore(),
            ["dialogue"] = _ => new JsonObject { ["reply"] = "局所の規則の積み重ねでしょうか。" },
            ["dialogue-final"] = _ => new JsonObject
            {
                ["reply"] = "面白かったです。",
                ["new_questions"] = newQuestions?.DeepClone() ?? new JsonArray(),
                ["takeaway"] = "設計図の無い協調",
            },
        });
        return (stranger, head);
    }

    [TestMethod(DisplayName = "よそ者との対話: 相手が先に話し、決めた往復で終わり、生まれた問いを個性の問いとして出どころつきで足す")]
    [Ignore(Waiting)]
    public async Task TalksAndAddsSelfQuestions()
    {
        var store = Helpers.FreshStore();
        var (stranger, head) = PairHeads(JsonNode.Parse("""
            [{
              "text": "設計図を持たない群れは、どうやって巣の換気を保つのか",
              "theme": "群れの知恵",
              "track": "owner",
              "interest": 0.9,
              "importance": 0.6,
              "feasibility": 0.8
            }]
            """)!.AsArray());
        var (dialogue, _) = await Talk(store, head, stranger, 3, Now0925, () => 0);
        Assert.AreEqual(Stranger.StrangerFields[0], dialogue.Field);
        Assert.AreSequenceEqual(
            new[] { "stranger", "ashi", "stranger", "ashi", "stranger", "ashi" },
            dialogue.Turns.Select(t => t.By).ToList());
        Assert.AreEqual("設計図の無い協調", dialogue.Takeaway);
        // 相手には持ち主の地図を見せない。Ashi の側の system にも地図は入れない
        foreach (var c in stranger.Calls.Concat(head.Calls))
        {
            Assert.DoesNotContain("<owner>", c.System);
            Assert.IsEmpty(c.Tools ?? []);
        }
        // Ashi の側には相手の言葉を <stranger> で囲って渡す
        Assert.Contains("<stranger>", head.Calls[0].Prompt);
        var added = store.Questions().FirstOrDefault(x => x.Source == "stranger");
        Assert.IsNotNull(added);
        Assert.AreEqual("self", added.Track);
        Assert.AreEqual($"fake:{Stranger.StrangerFields[0]}", added.Via);
        Assert.HasCount(1, store.RecentDialogues(1)[0].Added);
        // ownerPull では、持ち主の外から来たものとして数える
        var pull = Guard.OwnerPull(store.Questions(), ["5yuim"]);
        Assert.AreEqual(0, pull.FromOwner);
        Assert.AreEqual(1, pull.Known);
    }

    [TestMethod(DisplayName = "Ashi の改善案(2026-09-26): 会話で記憶だけで言ったことは、確かめる問い(verify)にして控える")]
    [Ignore(Waiting)]
    public async Task UnverifiedBecomesCheck()
    {
        var store = Helpers.FreshStore();
        var head = Head(new()
        {
            ["dialogue"] = _ => new JsonObject { ["reply"] = "たしか 35‰ だったはず" },
            ["dialogue-final"] = _ => Json.Obj("""
                { "reply": "またね", "new_questions": [], "takeaway": "t", "unverified": ["パリ南東線の最急勾配は 35‰"] }
                """),
        });
        await Talk(store, head, StrangerSays("鉄道の勾配の話をしよう"), 2, Now0925, () => 0);
        var check = store.Questions().FirstOrDefault(x => x.Verify == true);
        Assert.IsNotNull(check);
        Assert.Contains("パリ南東線の最急勾配は 35‰", check.Text);
        Assert.AreEqual("self", check.Track);
        Assert.AreEqual("stranger", check.Source);
        Assert.AreEqual("確かめること", check.Theme);
    }

    [TestMethod(DisplayName = "Ashi の改善案(2026-09-26): 足が印で拾った文は締めで頭に分けさせ、自分についての発言・前提にしただけの話は確かめの問いにしない")]
    [Ignore(Waiting)]
    public async Task MarkedSentencesSorted()
    {
        var store = Helpers.FreshStore();
        var finalPrompt = "";
        var head = Head(new()
        {
            ["dialogue"] = _ => new JsonObject
            {
                ["reply"] = "確かめていないことを書き出した一覧が、わたしにはあります。数字は記憶だけで言うと、もっと低かったはずです。",
            },
            ["dialogue-final"] = req =>
            {
                finalPrompt = req.Prompt;
                return Json.Obj("""
                    {
                      "reply": "その数字は確かめていないので、あなたの話を前提に考えます。またね",
                      "new_questions": [],
                      "takeaway": "t",
                      "unverified": [],
                      "accepted": ["死亡率は 10% から 1% に下がった"],
                      "about_self": ["確かめていないことを書き出した一覧がある"]
                    }
                    """);
            },
        });
        var r = await Talk(store, head, StrangerSays("ゼンメルワイスの病棟では死亡率が 10% から 1% に下がった"), 2, Now0925, () => 0);
        Assert.Contains("足が、あなたのこれまでの発言から", finalPrompt);
        Assert.Contains("確かめていないことを書き出した一覧", finalPrompt);
        // 頭が分けた結果に従い、締めの断りも積まない
        Assert.IsEmpty(store.Questions().Where(x => x.Verify == true).ToList());
        Assert.AreSequenceEqual(new[] { "確かめていないことを書き出した一覧がある" }, r.Dialogue.AboutSelf ?? []);
        Assert.HasCount(1, r.Dialogue.Accepted ?? []);
    }

    [TestMethod(DisplayName = "Ashi の改善案(2026-09-26): 相手に押し返された発言と、足がさいころで選んだ言い切りの事実を、種類つきの確かめの問いにする")]
    [Ignore(Waiting)]
    public async Task PushbackAndSpot()
    {
        var store = Helpers.FreshStore();
        var finalPrompt = "";
        var head = Head(new()
        {
            ["dialogue"] = _ => new JsonObject { ["reply"] = "土星の環はほとんどが岩石でできています。観測の歴史は長いです。" },
            ["dialogue-final"] = req =>
            {
                finalPrompt = req.Prompt;
                return Json.Obj("""
                    {
                      "reply": "またね", "new_questions": [], "takeaway": "t", "unverified": [], "accepted": [], "about_self": [],
                      "pushed_back": ["土星の環はほとんどが岩石でできている"],
                      "spot_check": "土星の環の観測の歴史は 17 世紀に始まる"
                    }
                    """);
            },
        });
        // 0 はさいころが当たる (SPOT_RATE より小さい)
        var r = await Talk(store, head, StrangerSays("それは違う。土星の環は氷が主だよ"), 2, Now0925, () => 0);
        Assert.Contains("足がさいころで選んだ、あなたの発言", finalPrompt);
        var checks = store.Questions().Where(x => x.Verify == true).ToList();
        Assert.AreSequenceEqual(new[] { "pushback", "spot" }, checks.Select(x => x.VerifyKind ?? "").Order(StringComparer.Ordinal).ToList());
        Assert.Contains("押し返されたこと", checks.First(x => x.VerifyKind == "pushback").Text);
        Assert.HasCount(1, r.Dialogue.PushedBack ?? []);
        Assert.IsNotNull(r.Dialogue.Spot);
        Assert.Contains("17 世紀", r.Dialogue.Spot.Claim);
    }

    [TestMethod(DisplayName = "Ashi の改善案(2026-09-26): 言い切った文の候補から、短い文・問いかけ・確かめていないと断った文は除く")]
    [Ignore("guard 待ち (markedClaims)")]
    public void SpotSentenceCandidates()
    {
        Assert.IsNull(Stranger.SpotSentence(["短い。", "これはどう思いますか、という長めの問いかけですか?"], () => 0));
        Assert.AreEqual(
            "土星の環はほとんどが氷でできていると言われています。",
            Stranger.SpotSentence([
                "たしか記憶だけで言うと、土星の環は岩石でできているはずです。",
                "土星の環はほとんどが氷でできていると言われています。",
            ], () => 0));
    }

    [TestMethod(DisplayName = "Ashi の改善案(2026-09-26): 相手の話を受け入れただけのものは、確かめの問いにせず会話に残して内省で見せる")]
    [Ignore(Waiting)]
    public async Task AcceptedIsNotCheck()
    {
        var store = Helpers.FreshStore();
        var head = Head(new()
        {
            ["dialogue"] = _ => new JsonObject { ["reply"] = "聞いたことがあります" },
            ["dialogue-final"] = _ => Json.Obj("""
                { "reply": "またね", "new_questions": [], "takeaway": "t", "unverified": [], "accepted": ["30 分置いても中心は数度しか上がらない"] }
                """),
        });
        var r = await Talk(store, head, StrangerSays("肉は 30 分置いても中心は数度しか上がらない"), 2, Now0925, () => 0);
        Assert.IsEmpty(store.Questions().Where(x => x.Verify == true).ToList());
        Assert.AreSequenceEqual(new[] { "30 分置いても中心は数度しか上がらない" }, r.Dialogue.Accepted ?? []);
        Assert.HasCount(1, store.RecentDialogues(1)[0].Accepted ?? []);
    }

    // ---- proposals-1010.test.ts ----

    [TestMethod(DisplayName = "よそ者との会話の締めで総称の語の文を見せ、その主張から積む確かめの問いに印を付ける")]
    [Ignore(Waiting)]
    public async Task SweepingMarked()
    {
        var store = Helpers.FreshStore();
        var finalPrompt = "";
        var head = Head(new()
        {
            ["dialogue"] = _ => new JsonObject { ["reply"] = "プロは必ず肉を常温に戻します。" },
            ["dialogue-final"] = req =>
            {
                finalPrompt = req.Prompt;
                return Json.Obj("""
                    {
                      "reply": "またね", "new_questions": [], "takeaway": "t", "unverified": ["プロは必ず肉を常温に戻す"],
                      "accepted": [], "about_self": [], "pushed_back": [], "spot_check": ""
                    }
                    """);
            },
        });
        await Talk(store, head, StrangerSays("肉の話をしよう"), 2, Date("2026-10-10T03:00:00Z"), () => 0.99);
        Assert.Contains("総称・全称・確度の語", finalPrompt);
        var sw = store.Questions().FirstOrDefault(x => x.Verify == true);
        Assert.IsNotNull(sw);
        Assert.AreEqual("sweeping", sw.VerifyKind);
        Assert.AreSequenceEqual(new[] { "プロは必ず肉を常温に戻します。" }, store.RecentDialogues(1)[0].Sweeping ?? []);
    }

    // ---- proposals-1017.test.ts ----

    [TestMethod(DisplayName = "相手の言葉で引っ込めた主張と、きっかけの相手の主張を両方確かめの問いにする")]
    [Ignore(Waiting)]
    public async Task RetractBoth()
    {
        var store = Helpers.FreshStore();
        var head = Head(new()
        {
            ["dialogue"] = _ => new JsonObject { ["reply"] = "近くの側は割れています。" },
            ["dialogue-final"] = _ => Json.Obj("""
                {
                  "reply": "そこは引っ込めます。またね", "new_questions": [], "takeaway": "t", "unverified": [], "accepted": [],
                  "about_self": [], "pushed_back": [],
                  "retracted": [{ "mine": "近くの側の測定値は割れている", "because": "Freedman らの値は誤差を入れると 67 とも 73 とも重なる", "backing": "なし" }],
                  "spot_check": ""
                }
                """),
        });
        await Talk(store, head, StrangerSays("宇宙の膨張の話をしよう"), 2, Date("2026-10-17T03:00:00Z"), () => 0.99);
        var checks = store.Questions().Where(x => x.VerifyKind == "retract").ToList();
        Assert.HasCount(2, checks);
        Assert.Contains(x => x.Text.Contains("Freedman", StringComparison.Ordinal), checks);
        var d = store.RecentDialogues(1)[0];
        Assert.HasCount(1, d.Retracted ?? []);
        // 相手が何を添えていたかも残す (合わせただけかを後で数える)
        Assert.IsNotNull(d.Retracted);
        Assert.AreEqual("なし", d.Retracted[0].Backing);
    }

    [TestMethod(DisplayName = "直前 FIELD_REST 回の会話の分野は、次のさいころで選ばない")]
    [Ignore(Waiting)]
    public async Task FieldRestInTalks()
    {
        var store = Helpers.FreshStore();
        var fields = new List<string>();
        for (var i = 0; i <= Stranger.FieldRest + 1; i++)
        {
            var head = Head(new()
            {
                ["dialogue"] = _ => new JsonObject { ["reply"] = "なるほど" },
                ["dialogue-final"] = _ => new JsonObject { ["reply"] = "またね", ["takeaway"] = "t" },
            });
            // いつも先頭の分野を引くさいころ
            fields.Add((await Talk(store, head, StrangerSays("やあ"), 1, Date("2026-10-17T03:00:00Z"), () => 0)).Dialogue.Field);
        }
        // いつも先頭を引くさいころでも、FIELD_REST + 1 回は別々の分野になる
        Assert.HasCount(Stranger.FieldRest + 1, fields.Take(Stranger.FieldRest + 1).ToHashSet());
        // FIELD_REST 回休んだ分野はまた選べる
        Assert.AreEqual(fields[0], fields[Stranger.FieldRest + 1]);
    }

    // ---- proposals-1110-a.test.ts ----

    private static readonly DateTimeOffset Now1110 = Date("2026-11-10T03:00:00Z");

    /// <summary>締めの答えの、空の欄</summary>
    private const string FinalEmpty = """
        { "reply": "またね", "new_questions": [], "takeaway": "t", "unverified": [], "accepted": [], "about_self": [],
          "pushed_back": [], "retracted": [], "spot_check": "" }
        """;

    /// <summary>よそ者と 2 往復話す。rng が 0 なら、さいころの文も選ぶ</summary>
    private static Task<StrangerTalk> Talk1110(Store store, JsonObject closing, string? said = null, Func<double>? rng = null) =>
        Talk(store,
            Head(new()
            {
                ["dialogue"] = _ => new JsonObject { ["reply"] = said ?? "なるほど。" },
                ["dialogue-final"] = _ => Merge(FinalEmpty, closing),
            }),
            StrangerSays("話をしよう"), 2, Now1110, rng ?? (() => 0.99));

    private const string ViewMine = "後から探す言葉は、正解を持ち運ぶための圧縮である。";
    private const string ViewBecause = "言葉は後から来て、次の読みを変える探索の道具になる。";

    [TestMethod(DisplayName = "解釈の言い方の引っ込めは確かめの問いにしない(P9): checkable が false なら問いにせず、会話の記録には残す")]
    [Ignore(Waiting)]
    public async Task CheckableFalse()
    {
        var store = Helpers.FreshStore();
        var (dialogue, _) = await Talk1110(store, new JsonObject
        {
            ["retracted"] = new JsonArray(new JsonObject { ["mine"] = ViewMine, ["because"] = ViewBecause, ["backing"] = "なし", ["checkable"] = false }),
        });
        Assert.IsEmpty(store.Questions().Where(x => x.Verify == true).ToList());
        Assert.HasCount(1, dialogue.Retracted ?? []);
        var r = dialogue.Retracted![0];
        Assert.AreEqual(ViewMine, r.Mine);
        Assert.AreEqual(ViewBecause, r.Because);
        Assert.AreEqual("なし", r.Backing);
        Assert.IsFalse(r.Checkable);
        var saved = store.RecentDialogues(1)[0].Retracted;
        Assert.IsNotNull(saved);
        Assert.IsFalse(saved[0].Checkable);
    }

    [TestMethod(DisplayName = "解釈の言い方の引っ込めは確かめの問いにしない(P9): checkable が true・無い・真偽値でないときは、これまで通り両方を問いにする")]
    [Ignore(Waiting)]
    public async Task CheckableOther()
    {
        foreach (var checkable in new JsonNode?[] { true, null, "いいえ" })
        {
            var store = Helpers.FreshStore();
            var item = new JsonObject
            {
                ["mine"] = "近くの側の測定値は割れている",
                ["because"] = "Freedman らの値は誤差を入れると 67 とも 73 とも重なる",
                ["backing"] = "出典",
            };
            if (checkable is not null) item["checkable"] = checkable;
            var (dialogue, _) = await Talk1110(store, new JsonObject { ["retracted"] = new JsonArray(item) });
            Assert.HasCount(2, store.Questions().Where(x => x.VerifyKind == "retract").ToList());
            // 問いにしたものには印を残さない (古い行と同じ形)
            Assert.IsNull(dialogue.Retracted?[0].Checkable);
        }
    }

    private const string Said = "ワニトカゲギスの仲間は赤い光を出し、ほかの深海魚には見えない波長で獲物を照らす";
    private const string Spot = "ワニトカゲギスの仲間は、ほかの深海魚には見えない赤い光で獲物を照らしている";

    [TestMethod(DisplayName = "言ったことと、さいころの言い切りの重複(P10): さいころの事実が言ったことと同じなら積まず、落としたことを会話の記録に残す")]
    [Ignore(Waiting)]
    public async Task SpotDuplicate()
    {
        var store = Helpers.FreshStore();
        var (dialogue, _) = await Talk1110(store,
            new JsonObject { ["unverified"] = new JsonArray(Said), ["spot_check"] = Spot },
            $"{Spot}。", () => 0);
        var checks = store.Questions().Where(x => x.Verify == true).ToList();
        Assert.HasCount(1, checks);
        Assert.Contains(Said, checks[0].Text);
        Assert.IsNull(checks[0].VerifyKind);
        Assert.IsNotNull(dialogue.Spot);
        Assert.AreEqual($"{Spot}。", dialogue.Spot.Sentence);
        Assert.AreEqual(Spot, dialogue.Spot.Claim);
        Assert.AreEqual(Said, dialogue.Spot.Duplicate);
        var log = store.RecentLog(1)[0];
        Assert.AreEqual("stranger", log.Event);
        Assert.IsNotNull(log["spotDuplicate"]);
        Assert.AreEqual(Said, log["spotDuplicate"]!.GetValue<string>());
    }

    [TestMethod(DisplayName = "言ったことと、さいころの言い切りの重複(P10): 別の事実なら、さいころの問いも積む")]
    [Ignore(Waiting)]
    public async Task SpotOther()
    {
        var store = Helpers.FreshStore();
        const string other = "赤い光は水深 10 m ほどでほとんど吸収される";
        var (dialogue, _) = await Talk1110(store,
            new JsonObject { ["unverified"] = new JsonArray(Said), ["spot_check"] = other },
            $"{other}という話です。", () => 0);
        Assert.HasCount(1, store.Questions().Where(x => x.VerifyKind == "spot").ToList());
        Assert.HasCount(2, store.Questions().Where(x => x.Verify == true).ToList());
        Assert.IsNull(dialogue.Spot?.Duplicate);
    }

    [TestMethod(DisplayName = "言ったことと、さいころの言い切りの重複(P10): 締めの頼みに、ほかの欄に書いた事実なら spot_check は空と書く")]
    [Ignore(Waiting)]
    public async Task SpotPromptSaysEmpty()
    {
        var store = Helpers.FreshStore();
        var head = Head(new()
        {
            ["dialogue"] = _ => new JsonObject { ["reply"] = $"{Spot}。" },
            ["dialogue-final"] = _ => Json.Obj(FinalEmpty),
        });
        await Talk(store, head, StrangerSays("やあ"), 2, Now1110, () => 0);
        Assert.Contains(
            "同じ事実を unverified・pushed_back・retracted に書いたなら、spot_check は空にしてください",
            head.Calls[^1].Prompt);
    }

    private const string Claim = "ジルコン中では Li と Ti はどちらも拡散しやすい(乱れやすい)元素である。";
    private const string Back = "それから、さっき Li と Ti を同じ「乱れやすい」側に並べたのは、記憶で言った雑な並べ方でした。";

    [TestMethod(DisplayName = "言ったことと、それを引っ込めたことを組にする(P5): 会話から出た 2 本の問いに、互いの ID を持たせて一緒に歩かせる")]
    [Ignore(Waiting)]
    public async Task PairBackAndClaim()
    {
        var store = Helpers.FreshStore();
        // 取り消しの文は締めの発言にあり、足が「記憶で言」の印で拾う
        await Talk1110(store, new JsonObject { ["reply"] = $"{Back}またね。", ["unverified"] = new JsonArray(Claim) });
        var checks = store.Questions().Where(x => x.Verify == true).ToList();
        Assert.HasCount(2, checks);
        var a = checks.FirstOrDefault(x => x.Text.StartsWith($"「{Claim}」", StringComparison.Ordinal));
        var b = checks.FirstOrDefault(x => x.Text.StartsWith($"「{Back}」", StringComparison.Ordinal));
        Assert.IsNotNull(a);
        Assert.IsNotNull(b);
        Assert.AreEqual(b.Id, a.PairOf);
        Assert.AreEqual(a.Id, b.PairOf);
        Assert.AreSequenceEqual(new[] { b.Id }, Guard.GroupMates(a, [], store.Questions()).Select(x => x.Id).ToList());
        Assert.AreSequenceEqual(new[] { a.Id }, Guard.GroupMates(b, null, store.Questions()).Select(x => x.Id).ToList());
    }

    [TestMethod(DisplayName = "言ったことと、それを引っ込めたことを組にする(P5): 引っ込めた主張と、きっかけの相手の主張も組にする")]
    [Ignore(Waiting)]
    public async Task PairRetracted()
    {
        var store = Helpers.FreshStore();
        await Talk1110(store, new JsonObject
        {
            ["retracted"] = new JsonArray(new JsonObject
            {
                ["mine"] = "近くの側の測定値は割れている",
                ["because"] = "Freedman らの値は誤差を入れると 67 とも 73 とも重なる",
                ["backing"] = "出典",
                ["checkable"] = true,
            }),
        });
        var rs = store.Questions().Where(x => x.VerifyKind == "retract").ToList();
        Assert.HasCount(2, rs);
        Assert.AreEqual(rs[1].Id, rs[0].PairOf);
        Assert.AreEqual(rs[0].Id, rs[1].PairOf);
    }

    [TestMethod(DisplayName = "言ったことと、それを引っ込めたことを組にする(P5): 引っ込めた主張と同じ主張が言ったことにもあれば、引っ込めた側の 1 本にする")]
    [Ignore(Waiting)]
    public async Task RetractWinsOverSaid()
    {
        var store = Helpers.FreshStore();
        await Talk1110(store, Json.Obj("""
            {
              "unverified": ["近くの側の測定値は割れていると言った", "遠くの側の値は 67 で揃っている"],
              "retracted": [{
                "mine": "近くの側の測定値は割れている",
                "because": "Freedman らの値は誤差を入れると 67 とも 73 とも重なる",
                "backing": "なし",
                "checkable": true
              }]
            }
            """));
        var checks = store.Questions().Where(x => x.Verify == true).ToList();
        Assert.HasCount(3, checks);
        var near = checks.Where(x => x.Text.StartsWith("「近くの側", StringComparison.Ordinal)).ToList();
        Assert.HasCount(1, near);
        Assert.AreEqual("retract", near[0].VerifyKind);
    }

    // ---- proposals-1110-c.test.ts ----

    private static Task<StrangerTalk> Talk1110c(Store store, string final) =>
        Talk(store,
            Head(new()
            {
                ["dialogue"] = _ => new JsonObject { ["reply"] = "ふつうの返事です。" },
                ["dialogue-final"] = _ => new JsonObject { ["reply"] = final, ["takeaway"] = "t" },
            }),
            StrangerSays("やあ"), 2, Date("2026-11-10T12:00:00"), () => 0.99);

    [TestMethod(DisplayName = "よそ者との会話に、後の返事に出た型も残す。最初の返事の欄は変えない")]
    [Ignore(Waiting)]
    public async Task PatternsByReplyKept()
    {
        var store = Helpers.FreshStore();
        store.SaveWalk(store.Walk() with { SelfPatterns = ["足し算", "掛け算", "寄り道"] });
        await Talk1110c(store, "それは足し算というより掛け算で、足し算ではない。またね");
        var d = store.RecentDialogues(1)[0];
        Assert.IsNotNull(d.PatternsByReply);
        Assert.HasCount(1, d.PatternsByReply);
        Assert.AreEqual(2, d.PatternsByReply[0].Reply);
        Assert.AreSequenceEqual(
            new[] { ("足し算", 2), ("掛け算", 1) },
            d.PatternsByReply[0].Hits.Select(h => (h.Word, h.Count)).ToList());
        // patterns は今まで通り、最初の返事に出た語だけ
        Assert.IsEmpty(d.Patterns ?? [new PatternHit()]);

        await Talk1110c(store, "またね");
        Assert.IsNull(store.RecentDialogues(1)[0].PatternsByReply);
    }

    // ---- decisions-1111.test.ts ----

    private static Question FromStranger(string field, Func<Question, Question>? over = null) =>
        Helpers.Q(q =>
        {
            var s = q with { Source = "stranger", Via = $"fake:{field}" };
            return over is null ? s : over(s);
        });

    [TestMethod(DisplayName = "よそ者の分野は、最近の分野を外し、開いた持ち帰りの多い分野を引きにくくする: 直前 FIELD_REST 回の分野は選ばない")]
    public void PickFieldRest()
    {
        Assert.AreEqual(10, Stranger.FieldRest);
        var recent = Stranger.StrangerFields.Take(Stranger.FieldRest).ToList();
        for (var i = 0; i < 50; i++)
        {
            var (field, _) = Stranger.PickField([.. recent], [], () => i / 50.0);
            Assert.DoesNotContain(field, recent);
        }
        // さいころが 0 なら、残った分野の先頭
        Assert.AreEqual(Stranger.StrangerFields[Stranger.FieldRest], Stranger.PickField([.. recent], [], () => 0).Field);
        // 全部が直前に出ていたら (分野を減らしたときなど)、外さずに振る
        Assert.AreEqual(Stranger.StrangerFields[0], Stranger.PickField([.. Stranger.StrangerFields], [], () => 0).Field);
    }

    [TestMethod(DisplayName = "よそ者の分野は、最近の分野を外し、開いた持ち帰りの多い分野を引きにくくする: 数えるのは、その分野の会話から持ち帰った、開いた確かめでない問いだけ")]
    public void OpenByField()
    {
        var open = Stranger.OpenByField([
            FromStranger("地質学"),
            FromStranger("地質学"),
            FromStranger("地質学", q => q with { Verify = true }),
            FromStranger("地質学", q => q with { Status = "answered" }),
            FromStranger("音楽"),
            Helpers.Q(q => q with { Source = "chat", Via = "fake:地質学" }),
            Helpers.Q(q => q with { Source = "stranger" }),
        ]);
        Assert.AreSequenceEqual(
            new[] { new KeyValuePair<string, int>("地質学", 2), new KeyValuePair<string, int>("音楽", 1) },
            open.ToList());
    }

    [TestMethod(DisplayName = "よそ者の分野は、最近の分野を外し、開いた持ち帰りの多い分野を引きにくくする: 持ち帰りが開いている分野は、1 / (1 + 本数) の重みで引く")]
    public void PickFieldWeights()
    {
        var first = Stranger.StrangerFields[0];
        var second = Stranger.StrangerFields[1];
        // 先頭の分野に 3 本開いている: 重みは 0.25、ほかは 1。合計 19.25
        List<Question> qs = [FromStranger(first), FromStranger(first), FromStranger(first)];
        var total = 0.25 + (Stranger.StrangerFields.Length - 1);
        Assert.AreEqual((first, 3), Stranger.PickField([], qs, () => 0.2 / total));
        // 重みが無ければ先頭の分野に当たる目 (0.5 / 20) でも、次の分野へ移る
        Assert.AreEqual((second, 0), Stranger.PickField([], qs, () => 0.5 / total));
        Assert.AreEqual(first, Stranger.PickField([], [], () => 0.5 / Stranger.StrangerFields.Length).Field);
        // さいころが上の端でも、最後の分野に収まる
        Assert.AreEqual(Stranger.StrangerFields[^1], Stranger.PickField([], qs, () => 0.999999).Field);
    }
}
