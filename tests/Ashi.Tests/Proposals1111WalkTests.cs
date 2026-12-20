using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.WalkTestsCKit;

namespace Ashi.Tests;

/// <summary>tests/proposals-1111.test.ts のうち、step を通す部分 (guard は Proposals1111GuardTests)</summary>
[TestClass]
public sealed class Proposals1111WalkTests
{
    private static readonly DateTimeOffset Now = Date("2026-11-11T12:00:00");

    private static JsonObject ReflectAnswer(JsonObject? over = null) => With(Json.Obj("""
        { "diary": "d", "self": "私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。", "next_steps": [], "bridge_ideas": [], "proposals": [], "posts": [], "merges": [], "themes": [], "owner_corrections": [], "withdrawn_corrections": [] }
        """), over);

    /// <summary>1 歩歩いて内省まで進め、内省に渡したプロンプトを返す</summary>
    private static async Task<string> ReflectOnce(Store store, JsonObject? over = null, JsonObject? walked = null)
    {
        var w = store.Walk();
        store.SaveWalk(w with { Steps = w.LastReflectStep + 4, SleepingUntil = null });
        var head = new FakeHead(new()
        {
            ["profile"] = _ => Json.Obj("""{ "owner": "# 持ち主の興味の地図", "new_questions": [] }"""),
            ["explore"] = _ => Helpers.Explore(walked),
            ["reflect"] = _ => ReflectAnswer(over),
        });
        await Step(store, head, Now, 0.99);
        var prompt = head.Calls.FirstOrDefault(c => c.Task == "reflect")?.Prompt;
        Assert.IsNotNull(prompt);
        return prompt;
    }

    private static readonly string Advice = At("2026-10-24T21:15:00");

    private static ChatEntry ChatEntryAt(string when, string question) =>
        new() { At = when, By = "持ち主", Question = question, Reply = "返事", Usd = 0 };

    /// <summary>同じ助言への訂正の言い換え (指す返事の欄が無い、前の形の台帳)</summary>
    private static readonly string[] Pile =
    [
        "#45799 の助言で、納期の交渉は先に価格を固めるべきと言ったが、根拠にした調査は別の業種のものだった",
        "#45799 の助言の根拠にした調査は別の業種のもので、納期の交渉は先に価格を固めるべきとは言えなかった",
        "納期の交渉は先に価格を固めるべきという #45799 の助言は、別の業種の調査を根拠にしていた",
        "#45799 の助言で根拠にした調査は別の業種のものだった。納期の交渉で先に価格を固めるべきとまでは言えない",
        "#45799 の助言(納期の交渉は先に価格を固めるべき)は、根拠の調査が別の業種のものだったので弱い",
        "別の業種の調査を根拠に、#45799 で納期の交渉は先に価格を固めるべきと助言していた",
    ];

    private static List<OwnerCorrection> PileList() =>
        Pile.Select((text, i) => new OwnerCorrection { Id = $"f{i + 1}", Text = text, At = At($"2026-10-{25 + i}T09:00:00") }).ToList();

    private static OwnerCorrection Stray() =>
        new() { Id = "s1", Text = "関税の税率の表は 2024 年版を見ていた", At = At("2026-10-22T09:00:00") };

    private const string D1 = "渡していない訂正を、指している持ち主への返事ごとに束ねて見せる(62a79425): ";

    [TestMethod(DisplayName = D1 + "内省では束ねて並べ、まとめ直しを促す。足は自分ではまとめ直さない")]
    public async Task ReflectGroupsCorrections()
    {
        var store = Helpers.FreshStore("a");
        store.AppendChat(ChatEntryAt(Advice, "#45799 の納期はどう交渉する?"));
        store.SaveWalk(store.Walk() with { OwnerCorrections = [Stray(), .. PileList()] });
        var prompt = await ReflectOnce(store);
        Assert.Contains("まだ渡していないもの(7 本。", prompt);
        Assert.Contains("▼ 指す返事の記録が無いが、文字の近いもの 6 本", prompt);
        Assert.Contains("→ ここに 6 本ある(3 本を超えた)", prompt);
        Assert.Contains("足はまとめ直さない", prompt);
        Assert.Contains("▼ 指す返事の記録が無いもの 1 本", prompt);
        Assert.Contains($"[s1] {Stray().Text}", prompt);
        // 頭が何も書かなければ、台帳はそのまま
        Assert.AreSequenceEqual(
            new[] { "s1", "f1", "f2", "f3", "f4", "f5", "f6" },
            (store.Walk().OwnerCorrections ?? []).Select(c => c.Id).ToList());
    }

    [TestMethod(DisplayName = D1 + "頭がまとめ直すと、取り下げた分が外れ、まとめた 1 本が指す返事を持つ。次の内省ではその返事の下に並ぶ")]
    public async Task HeadRegroups()
    {
        var store = Helpers.FreshStore("a", "b");
        store.AppendChat(ChatEntryAt(Advice, "#45799 の納期はどう交渉する?"));
        store.SaveWalk(store.Walk() with { OwnerCorrections = [Stray(), .. PileList()] });
        await ReflectOnce(store, Json.Obj("""
            {
              "withdrawn_corrections": ["f1", "f2", "f3", "f4", "f5", "f6"],
              "owner_corrections": [
                { "text": "#45799 の助言(納期の交渉は先に価格を固める)は、根拠の調査が別の業種のものだった", "reply_at": "2026-10-24 21:15" }
              ]
            }
            """));
        var pending = Guard.PendingCorrections(store.Walk().OwnerCorrections);
        Assert.AreSequenceEqual(new[] { "s1" }, pending.Select(c => c.Id).Take(1).ToList());
        Assert.HasCount(2, pending);
        Assert.AreEqual(Advice, pending[1].ChatAt);

        var next = await ReflectOnce(store);
        Assert.Contains("▼ 2026-10-24 21:15 の持ち主への返事について 1 本(持ち主: #45799 の納期はどう交渉する?)", next);
        Assert.DoesNotContain("→ ここに", next);
    }

    [TestMethod(DisplayName = D1 + "足が確かめた訂正は、問いが生まれた返事を指す。束が 3 本を超えても、足が確かめた分は取り下げられない")]
    public async Task VerifiedCorrectionKept()
    {
        var store = Helpers.FreshStore("a");
        store.AppendChat(ChatEntryAt(Advice, "#45799 の納期はどう交渉する?"));
        var debt = Helpers.Q(x => x with
        {
            Id = "d0000001",
            Text = "持ち主に「業界の平均の納期は 30 日」と言った。合っているか",
            Theme = "確かめること",
            Verify = true,
            Source = "chat",
            CreatedAt = Advice,
        });
        // 持ち主への借りは、ほかの問いより先に歩く
        store.SaveQuestions([.. store.Questions(), debt]);
        store.SaveWalk(store.Walk() with
        {
            OwnerCorrections = PileList().Take(3).Select(c => c with { ChatAt = Advice }).ToList(),
        });
        var prompt = await ReflectOnce(
            store,
            Json.Obj("""{ "withdrawn_corrections": ["f1", "f2", "f3", "zzzz"] }"""),
            Json.Obj("""{ "correction": "業界の平均の納期は 30 日ではなく 45 日だった", "answered": true }"""));
        var ledger = store.Walk().OwnerCorrections ?? [];
        var verified = ledger.FirstOrDefault(c => c.QuestionId == debt.Id);
        Assert.IsNotNull(verified);
        Assert.AreEqual(Advice, verified.ChatAt);
        Assert.Contains("▼ 2026-10-24 21:15 の持ち主への返事について 4 本", prompt);
        Assert.Contains($"[{verified.Id}] (足が確かめた訂正)", prompt);
        Assert.Contains("→ ここに 4 本ある(3 本を超えた)", prompt);
        Assert.Contains("reply_at は 2026-10-24 21:15", prompt);
        // 内省が自分で書いた 3 本は外れ、足が確かめた 1 本は残る
        Assert.AreSequenceEqual(new[] { verified.Id }, ledger.Select(c => c.Id).ToList());
        await ReflectOnce(store, new JsonObject { ["withdrawn_corrections"] = new JsonArray(verified.Id) });
        Assert.AreSequenceEqual(new[] { verified.Id }, (store.Walk().OwnerCorrections ?? []).Select(c => c.Id).ToList());
    }

    // 作った例。本番の 6be30c48 (Richardson 2010 を読んだノート) と 93d33daa の中身は手元に無い
    private static readonly Note Richardson = new()
    {
        Id = "6be30c48",
        Title = "Richardson 2010: 作業記憶の負荷と遅延割引",
        Theme = "遅延割引",
        QuestionId = "aaaa0001",
        Summary = "Richardson (2010) は、作業記憶に負荷をかけると遅延割引が急になると報告した。参加者は大学生 48 人で、効果量は中程度だった。",
        CreatedAt = At("2026-11-10T10:00:00"),
    };
    private const string Body =
        "# Richardson 2010\n問い: 作業記憶と遅延割引の関係\n\n方法の節まで読めた。参加者は 48 人。https://example.org/richardson2010";

    private static readonly string Before = At("2026-11-01T00:00:00");
    private static Question Answered() => Helpers.Q(x => x with
    {
        Id = "93d33daa",
        Text = "Richardson 2010 の遅延割引の実験は、参加者が何人で効果量はどのくらいだったか",
        CreatedAt = Before,
    });
    private static Question FarQ() => Helpers.Q(x => x with { Id = "bbbb0003", Text = "江戸時代の囲碁の家元は、どうやって収入を得ていたか", CreatedAt = Before });
    private static Question SourceQ() => Helpers.Q(x => x with { Id = "aaaa0001", Text = "作業記憶に負荷をかけると、遅延割引は急になるのか", CreatedAt = Before });

    private const string D2 = "ノートが別の開いた問いに答えていそうなら、内省で知らせる(38a38fd2): ";

    [TestMethod(DisplayName = D2 + "内省に並べるだけで、足は閉じない。頭が close_by_note に書けば閉じる")]
    public async Task CloseHintsOnlyShown()
    {
        var store = Helpers.FreshStore("a");
        store.SaveQuestions([.. store.Questions(), SourceQ() with { Status = "answered" }, Answered(), FarQ()]);
        store.AddNote(Richardson, Body);
        var prompt = await ReflectOnce(store);
        Assert.Contains("閉じる候補(前回の内省の後に書いたノートが", prompt);
        Assert.Contains("精度は分からず", prompt);
        Assert.MatchesRegex(@"- ノート \[6be30c48\] Richardson 2010: 作業記憶の負荷と遅延割引 → 問い \[93d33daa\] .*(文字の近さ 0\.\d\d)", prompt);
        Assert.DoesNotContain("→ 問い [bbbb0003]", prompt);
        string? Open(string id) => store.Questions().FirstOrDefault(x => x.Id == id)?.Status;
        Assert.AreEqual("open", Open("93d33daa"));

        // 前回の内省より前のノートになったので、もう並べない。閉じるのは頭の申告だけ
        var next = await ReflectOnce(store, Json.Obj("""{ "close_by_note": [{ "question_id": "93d33daa", "note_id": "6be30c48" }] }"""));
        Assert.DoesNotContain("閉じる候補(", next);
        Assert.AreEqual("answered", Open("93d33daa"));
        Assert.AreEqual("6be30c48", store.Questions().First(x => x.Id == "93d33daa").AnsweredBy);
    }

    [TestMethod(DisplayName = D2 + "候補が無ければ、内省に節を出さない。頭も余分に呼ばない")]
    public async Task NoCloseHints()
    {
        var store = Helpers.FreshStore("a");
        store.SaveQuestions([.. store.Questions(), FarQ()]);
        store.AddNote(Richardson, Body);
        var w = store.Walk();
        store.SaveWalk(w with { Steps = w.LastReflectStep + 4 });
        var head = new FakeHead(new()
        {
            ["explore"] = _ => Helpers.Explore(),
            ["reflect"] = _ => ReflectAnswer(),
        });
        await Step(store, head, Now, 0.99);
        Assert.AreSequenceEqual(new[] { "explore", "reflect" }, head.Calls.Select(c => c.Task).ToList());
        Assert.DoesNotContain("閉じる候補(", head.Calls[1].Prompt);
    }
}
