using System.Globalization;
using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/proposals-1111.test.ts のうち、guard の関数を直接呼ぶ部分</summary>
[TestClass]
public sealed class Proposals1111GuardTests
{
    private static readonly DateTimeOffset Now = new(TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 11, 11, 12, 0, 0), TimeZoneInfo.Local));

    /// <summary>new Date(local).toISOString() (ローカル時刻の壁時計を ISO に。replyAt は localStamp で戻すので往復する)</summary>
    private static string At(string local) =>
        Time.Iso(new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(DateTime.ParseExact(local, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture), DateTimeKind.Unspecified),
            TimeZoneInfo.Local)));

    private static readonly string Advice = At("2026-10-24T21:15:00");
    private static readonly string Other = At("2026-10-20T08:30:00");

    private static ChatEntry ChatEntry(string when, string question) =>
        new() { At = when, By = "持ち主", Question = question, Reply = "返事", Usd = 0 };

    /// <summary>同じ助言への訂正の言い換え (指す返事の欄が無い、前の形の台帳)</summary>
    private static readonly string[] PileTexts =
    [
        "#45799 の助言で、納期の交渉は先に価格を固めるべきと言ったが、根拠にした調査は別の業種のものだった",
        "#45799 の助言の根拠にした調査は別の業種のもので、納期の交渉は先に価格を固めるべきとは言えなかった",
        "納期の交渉は先に価格を固めるべきという #45799 の助言は、別の業種の調査を根拠にしていた",
        "#45799 の助言で根拠にした調査は別の業種のものだった。納期の交渉で先に価格を固めるべきとまでは言えない",
        "#45799 の助言(納期の交渉は先に価格を固めるべき)は、根拠の調査が別の業種のものだったので弱い",
        "別の業種の調査を根拠に、#45799 で納期の交渉は先に価格を固めるべきと助言していた",
    ];

    private static List<OwnerCorrection> Pile() =>
        PileTexts.Select((text, i) => new OwnerCorrection { Id = $"f{i + 1}", Text = text, At = At($"2026-10-{25 + i}T09:00:00") }).ToList();

    private static OwnerCorrection Stray() =>
        new() { Id = "s1", Text = "関税の税率の表は 2024 年版を見ていた", At = At("2026-10-22T09:00:00") };

    [TestMethod(DisplayName = "頭が書いた日時を、分まで合う返事に引き当てる。合わなければ付けない")]
    public void ReplyAt()
    {
        List<ChatEntry> chats = [new() { At = Advice }, new() { At = Other }];
        Assert.AreEqual(Advice, Guard.ReplyAt("2026-10-24 21:15", chats));
        Assert.AreEqual(Advice, Guard.ReplyAt("10-24 21:15 の返事", chats));
        Assert.AreEqual(Other, Guard.ReplyAt("2026-10-20 8:30", chats));
        // 年が違う・分が違う・日付だけ・形が違うものは、当て推量で寄せない
        Assert.IsNull(Guard.ReplyAt("2025-10-24 21:15", chats));
        Assert.IsNull(Guard.ReplyAt("2026-10-24 21:16", chats));
        Assert.IsNull(Guard.ReplyAt("2026-10-24", chats));
        Assert.IsNull(Guard.ReplyAt("", chats));
        Assert.IsNull(Guard.ReplyAt(null, chats));
    }

    [TestMethod(DisplayName = "台帳に足すとき、指す返事を持たせる。文だけの前の形も受け取る")]
    public void AddWithReply()
    {
        List<ChatEntry> chats = [new() { At = Advice }];
        var output = Guard.AddOwnerCorrections(
            null,
            JsonNode.Parse("""
                [
                  { "text": "価格の話は根拠が弱かった", "reply_at": "2026-10-24 21:15" },
                  { "text": "在庫の数え方を言い間違えた", "reply_at": "2026-01-01 00:00" },
                  "季節の波の話は渡すだけ",
                  { "text": "  ", "reply_at": "2026-10-24 21:15" },
                  { "reply_at": "2026-10-24 21:15" }
                ]
                """),
            Now,
            chats: chats);
        Assert.AreSequenceEqual(
            new[] { ("価格の話は根拠が弱かった", (string?)Advice), ("在庫の数え方を言い間違えた", null), ("季節の波の話は渡すだけ", null) },
            output.Select(c => (c.Text, c.ChatAt)).ToArray());
        // 足が確かめた訂正は、問いが生まれた返事の時刻をそのまま持つ
        var verified = Guard.AddOwnerCorrections(output, "数字が外れていた", Now, "q1", chatAt: Other);
        Assert.AreEqual("q1", verified[^1].QuestionId);
        Assert.AreEqual(Other, verified[^1].ChatAt);
    }

    [TestMethod(DisplayName = "ほぼ同じ文は重ねない。指す返事が分かっていなかった内省の訂正なら、欄だけ埋める")]
    public void NoRepeatFillsChatAt()
    {
        List<OwnerCorrection> prev =
        [
            new() { Id = "f1", Text = PileTexts[0], At = At("2026-10-25T09:00:00") },
            new() { Id = "v1", Text = "時差の数字は足が確かめて外れていた", At = At("2026-10-26T09:00:00"), QuestionId = "q1" },
        ];
        var output = Guard.AddOwnerCorrections(
            prev,
            new JsonArray
            {
                new JsonObject { ["text"] = $"{PileTexts[0]}。", ["reply_at"] = "2026-10-24 21:15" },
                new JsonObject { ["text"] = "時差の数字は足が確かめて外れていた。", ["reply_at"] = "2026-10-24 21:15" },
            },
            Now,
            chats: [new() { At = Advice }]);
        Assert.HasCount(2, output);
        var want0 = prev[0] with { ChatAt = Advice };
        Assert.AreEqual((want0.Id, want0.Text, want0.At, want0.ChatAt, want0.QuestionId), (output[0].Id, output[0].Text, output[0].At, output[0].ChatAt, output[0].QuestionId));
        // 足が確かめたものには、頭の申告で欄を付けない
        Assert.AreSame(prev[1], output[1]);
        Assert.IsNull(output[1].ChatAt);
    }

    [TestMethod(DisplayName = "束ね方: 欄・問いの出どころ・文字の近さの順。足が確かめたものしか無い組は促さない")]
    public void GroupOrder()
    {
        var debt = Helpers.Q(q => q with { Id = "q1", Source = "chat", CreatedAt = Advice });
        List<OwnerCorrection> ledger =
        [
            Stray(),
            new() { Id = "a1", Text = PileTexts[0], At = At("2026-10-25T09:00:00"), ChatAt = Advice },
            // 欄は無いが、足が確かめた訂正。問いが生まれた返事から引く
            new() { Id = "v1", Text = "粗利の数字は足が確かめて外れていた", At = At("2026-10-26T09:00:00"), QuestionId = "q1" },
            // 欄も問いも無い古い項目。文字の近い組に寄せ、寄せたと分かる印を付ける
            new() { Id = "g1", Text = PileTexts[1], At = At("2026-10-27T09:00:00") },
            new() { Id = "o1", Text = "送料の話は渡すだけ", At = At("2026-10-28T09:00:00"), ChatAt = Other },
        ];
        var groups = Guard.GroupCorrections(
            ledger,
            [ChatEntry(Advice, "#45799 の納期はどう交渉する?"), ChatEntry(Other, "送料は?")],
            [debt]);
        Assert.AreSequenceEqual(
            new[] { "|s1|False", $"{Advice}|a1,v1,g1|False", $"{Other}|o1|False" },
            groups.Select(g => $"{g.ChatAt}|{string.Join(",", g.Items.Select(c => c.Item.Id))}|{g.Crowded}").ToArray());
        Assert.AreEqual("#45799 の納期はどう交渉する?", groups[1].Question);
        Assert.AreSequenceEqual(new[] { false, false, true }, groups[1].Items.Select(c => c.Guessed).ToArray());

        // 3 本を超えても、頭が取り下げられるものが 2 本無ければ、まとめ直しようがない
        var verifiedOnly = new[] { 1, 2, 3, 4 }
            .Select(i => new OwnerCorrection { Id = $"v{i}", Text = $"確かめた訂正その {i}", At = At($"2026-10-2{i}T09:00:00"), QuestionId = "q1" })
            .ToList();
        var only = Guard.GroupCorrections(verifiedOnly, [], [debt])[0];
        Assert.AreEqual(Advice, only.ChatAt);
        Assert.IsFalse(only.Crowded);
        Assert.AreEqual(3, Guard.CorrectionsPerReply);
    }

    [TestMethod(DisplayName = "本番の形(欄の無い 6 本の言い換え): 文字の近さで 1 組に寄せ、3 本を超えたと数える")]
    public void PileGroups()
    {
        var groups = Guard.GroupCorrections([Stray(), .. Pile()], [], []);
        Assert.AreSequenceEqual(
            new[] { "s1", "f1,f2,f3,f4,f5,f6" },
            groups.Select(g => string.Join(",", g.Items.Select(c => c.Item.Id))).ToArray());
        Assert.AreSequenceEqual(new[] { false, true }, groups.Select(g => g.Crowded).ToArray());
        // 3 本ちょうどは促さない
        Assert.AreSequenceEqual(new[] { false }, Guard.GroupCorrections(Pile().Take(3).ToList(), [], []).Select(g => g.Crowded).ToArray());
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

    private static string? BodyOf(string id) => id == Richardson.Id ? Body : null;

    private static readonly string Before = At("2026-11-01T00:00:00");

    private static Question Answered() => Helpers.Q(q => q with
    {
        Id = "93d33daa",
        Text = "Richardson 2010 の遅延割引の実験は、参加者が何人で効果量はどのくらいだったか",
        CreatedAt = Before,
    });

    private static Question Long() => Helpers.Q(q => q with
    {
        Id = "bbbb0001",
        Text = "遅延割引の研究でよく引かれる Richardson (2010) は、作業記憶の負荷で割引が急になると言っているらしいが、実際には何人の参加者で、どのくらいの効果量だったのか。追試はあるのか",
        CreatedAt = Before,
    });

    private static Question SameTopic() => Helpers.Q(q => q with { Id = "bbbb0002", Text = "遅延割引の割引率は年齢によって変わるか", CreatedAt = Before });

    private static Question Far() => Helpers.Q(q => q with { Id = "bbbb0003", Text = "江戸時代の囲碁の家元は、どうやって収入を得ていたか", CreatedAt = Before });

    private static Question Source() => Helpers.Q(q => q with { Id = "aaaa0001", Text = "作業記憶に負荷をかけると、遅延割引は急になるのか", CreatedAt = Before });

    [TestMethod(DisplayName = "問いの文字がノートの題と要約に出ていれば候補にする。元の問い・遠い問いは並べない")]
    public void CloseHintsByText()
    {
        var hints = Guard.CloseHints([Richardson], [Source(), Answered(), Long(), SameTopic(), Far()], BodyOf);
        Assert.AreSequenceEqual(new[] { "93d33daa", "bbbb0001" }, hints.Select(h => h.Question.Id).ToArray());
        Assert.AreEqual(new NoteRef("6be30c48", Richardson.Title), hints[0].Note);
        Assert.AreEqual("text", hints[0].By);
        foreach (var h in hints)
        {
            Assert.IsNotNull(h.Near);
            Assert.IsGreaterThanOrEqualTo(Guard.CloseHintMin, h.Near.Value);
        }
        // 長い言い方の問いは近さが下がる (0.5 だと落ちる)。取りこぼさない側に線を引いた
        Assert.IsNotNull(hints[1].Near);
        Assert.IsLessThan(0.6, hints[1].Near!.Value);
        Assert.AreEqual(0.4, Guard.CloseHintMin);
    }

    [TestMethod(DisplayName = "問いの ID がノートの本文に出ていれば、文字が遠くても候補にして先に並べる")]
    public void CloseHintsById()
    {
        string? WithId(string id) =>
            id == Richardson.Id ? $"{Body}\n\nついでに [bbbb0003] の家元の収入の話も、この論文の脚注に出ていた。" : null;
        var hints = Guard.CloseHints([Richardson], [Answered(), Far()], WithId);
        Assert.AreSequenceEqual(new[] { "bbbb0003|id", "93d33daa|text" }, hints.Select(h => $"{h.Question.Id}|{h.By}").ToArray());
        Assert.IsNotNull(hints[0].Excerpt);
        Assert.Contains("[bbbb0003] の家元の収入", hints[0].Excerpt!);
        // 別の ID の一部として出てきただけなら拾わない
        string? Partial(string id) => id == Richardson.Id ? "この数字は 0bbbb0003f という版の表から" : null;
        Assert.IsEmpty(Guard.CloseHints([Richardson], [Far()], Partial));
    }

    [TestMethod(DisplayName = "束ね直しただけのノート・閉じた問い・ノートより後に生まれた問い・前回の内省より前のノートは外す")]
    public void CloseHintsSkips()
    {
        Assert.IsEmpty(Guard.CloseHints([Richardson with { Incomplete = true }], [Answered()], BodyOf));
        Assert.IsEmpty(Guard.CloseHints([Richardson], [Answered() with { Status = "answered" }], BodyOf));
        // そのノートから出た問い (同じ時刻) は、文字が近くて当たり前
        Assert.IsEmpty(Guard.CloseHints([Richardson], [Answered() with { CreatedAt = Richardson.CreatedAt }], BodyOf));
        Assert.IsEmpty(Guard.CloseHints([Richardson], [Answered()], BodyOf, At("2026-11-10T11:00:00")));
        Assert.HasCount(1, Guard.CloseHints([Richardson], [Answered()], BodyOf, At("2026-11-10T09:00:00")));
    }

    [TestMethod(DisplayName = "内省に並べるのはノート 1 本につき 3 本、全部で 8 本まで")]
    public void ShownCloseHintsLimits()
    {
        var many = Enumerable.Range(0, 5).Select(i => Answered() with { Id = $"cccc000{i}" }).ToList();
        var one = Guard.CloseHints([Richardson], many, BodyOf);
        Assert.HasCount(5, one);
        Assert.HasCount(3, Guard.ShownCloseHints(one));
        var notes = Enumerable.Range(0, 4).Select(i => Richardson with { Id = $"dddd000{i}", Title = $"{Richardson.Title} その {i}" }).ToList();
        var wide = notes.SelectMany(n => one.Take(3).Select((h, j) => h with
        {
            Note = new NoteRef(n.Id, n.Title),
            Question = h.Question with { Id = $"{n.Id}-{j}" },
        })).ToList();
        Assert.HasCount(Guard.CloseHintsMax, Guard.ShownCloseHints(wide));
    }

    [TestMethod(DisplayName = "歩かれなかった問いの理由に、閉じる候補のノートを添える")]
    public void MissedPromisesWithHint()
    {
        List<Question> qs = [Source(), Answered(), SameTopic()];
        var hints = Guard.CloseHints([Richardson], qs, BodyOf);
        var r = Guard.MissedPromises(["93d33daa", "bbbb0002"], qs, [], [], hints);
        Assert.Contains("開いたまま選ばれなかった", r[0].Why);
        Assert.Contains("別の問いを歩いたノート [6be30c48]「Richardson 2010: 作業記憶の負荷と遅延割引」が閉じる候補", r[0].Why);
        Assert.Contains("close_by_note", r[0].Why);
        Assert.Contains("開いたまま選ばれなかった", r[1].Why);
        Assert.DoesNotContain("閉じる候補", r[1].Why);
    }
}
