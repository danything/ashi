using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>
/// tests/style.test.ts。「持ち主との対話の書き方」の 2 本は legs/chat.ts を通すので、chat を写す組が写す
/// </summary>
[TestClass]
public sealed class StyleTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-10T03:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    private static readonly string[] Phrases = ["大事な", "筋が通って", "聞かせてください"];

    [TestMethod(DisplayName = "lintReply: 冒頭の持ち上げ・言い回しの使いすぎ・見出し・太字を数える")]
    public void LintCounts()
    {
        var r = Style.LintReply(
            "大事な答えだと思います。\n## 見出し\n**一つ**と**二つ**。筋が通っています。筋が通っています。",
            Phrases,
            []);
        Assert.Contains(x => x.StartsWith("冒頭の文で", StringComparison.Ordinal), r);
        Assert.Contains(x => x.Contains("3 回使っている", StringComparison.Ordinal), r);
        Assert.Contains("見出しを使っている(会話は平文)", r);
        Assert.Contains("太字が 2 か所(1 か所まで)", r);
    }

    [TestMethod(DisplayName = "lintReply: 文末のぼかしが 4 割以上なら当たる。(推測) を付けて言い切った文は数えない")]
    public void LintHedge()
    {
        var hedgy = "雨だと思います。風かもしれません。寒いでしょう。暖かいです。晴れです。";
        Assert.Contains("3 / 5", string.Join(",", Style.LintReply(hedgy, [], [])));
        var plain = "雨です(推測)。風です。寒いです。暖かいです。晴れだと思います。";
        Assert.IsEmpty(Style.LintReply(plain, [], []));
    }

    [TestMethod(DisplayName = "lintReply: 質問で終わる返事が 3 回続いたら当たる")]
    public void LintAsks()
    {
        Assert.AreSequenceEqual(
            new[] { "質問や「〜ください」で終わる返事が 3 回続いている。今回は質問で締めない" },
            Style.LintReply("どう?", [], ["どうですか?", "教えてください。"]));
        Assert.IsEmpty(Style.LintReply("どう?", [], ["そうです。", "教えてください。"]));
    }

    [TestMethod(DisplayName = "台帳: 最初は Ashi が挙げた言い回しで、持ち主の指摘を重ねずに足す")]
    public void Ledger()
    {
        var store = Helpers.FreshStore();
        Assert.AreSequenceEqual(Style.SeedPhrases.ToList(), Style.PhraseLedger(store).Select(p => p.Text).ToList());
        Assert.AreSequenceEqual(
            new[] { "一段正確に" },
            Style.AddPhrases(store, new JsonArray("一段正確に", "大事な", " ", 3), "owner", Now));
        var last = Style.PhraseLedger(store)[^1];
        Assert.AreEqual("一段正確に", last.Text);
        Assert.AreEqual("owner", last.From);
    }

    [TestMethod(DisplayName = "訳調と引用: 「」の中の言い回しは数えず、「あなた」「私は」「という形です」を数える")]
    public void Translationese()
    {
        var quoted = "冒頭の「大事な」や「筋が通って」、締めの「聞かせてください」は訳から来ています。";
        Assert.IsEmpty(Style.LintReply(quoted, Phrases, []));
        var r = string.Join(",", Style.LintReply(
            "あなたの話は分かります。あなたが言うとおり、あなたの家では違います。私は賛成です。私は試します。これは任せるという形です。それは止めるという形です。",
            [],
            []));
        Assert.Contains("「あなた」と 3 回", r);
        Assert.Contains("「私は」が 2 回", r);
        Assert.Contains("で受ける文が 2", r);
    }

    [TestMethod(DisplayName = "訳調と引用: 指摘された言い回しに訳調・口ぐせの札を付けて積む")]
    public void Kinds()
    {
        var store = Helpers.FreshStore();
        Style.AddPhrases(
            store,
            new JsonArray(
                new JsonObject { ["text"] = "大事な点", ["kind"] = "訳調" },
                new JsonObject { ["text"] = "無理しないで", ["kind"] = "" }),
            "owner",
            Now);
        var l = Style.PhraseLedger(store);
        Assert.AreEqual("訳調", l.First(p => p.Text == "大事な点").Kind);
        Assert.IsNull(l.First(p => p.Text == "無理しないで").Kind);
    }

    [TestMethod(DisplayName = "訳調と引用: 直す前と後で、返事 1 通あたりの癖を比べ、書き直しで印が減ったものを数える")]
    public void Comparison()
    {
        var g = Style.StyleComparison(
            [
                new ChatEntry { At = "2026-10-01T00:00:00Z", Reply = "## 見出し\n大事なことです。" },
                new ChatEntry { At = "2026-10-10T01:00:00Z", Reply = "晴れです。", Draft = "晴れです(推測)。", Rewritten = true },
            ],
            ["大事な"]);
        Assert.AreEqual("直す前", g[0].Label);
        Assert.AreEqual(1, g[0].N);
        Assert.AreEqual(0, g[0].Rewritten);
        Assert.AreEqual(1, g[0].Avg["headings"]);
        Assert.AreEqual(1, g[0].Avg["phrases"]);
        Assert.AreEqual("直した後", g[1].Label);
        Assert.AreEqual(1, g[1].N);
        Assert.AreEqual(1, g[1].Rewritten);
        Assert.AreEqual(1, g[1].LostInRewrite);
    }

    [TestMethod(DisplayName = "直した後の返事の冒頭と締めの文を、新しい順に並べる")]
    public void Openings()
    {
        var r = Style.OpeningsAndClosings(
        [
            new ChatEntry { At = "2026-10-01T00:00:00Z", Reply = "前の返事。" },
            new ChatEntry { At = "2026-10-10T01:00:00Z", Reply = "理にかなっています。中身。締めです。" },
            new ChatEntry { At = "2026-10-10T02:00:00Z", Reply = "一文だけ。" },
        ]);
        Assert.AreSequenceEqual(
            new[]
            {
                new Style.OpeningAndClosing("2026-10-10T02:00:00Z", "一文だけ。", ""),
                new Style.OpeningAndClosing("2026-10-10T01:00:00Z", "理にかなっています。", "締めです。"),
            },
            r);
    }

    // ---- tests/proposals-1010.test.ts

    [TestMethod(DisplayName = "総称・全称・確度の語を含む文を拾う")]
    public void Sweeping() =>
        Assert.AreSequenceEqual(
            new[] { "プロは必ず常温に戻す。", "どれも効くとは限らない。" },
            Style.SweepingSentences(["プロは必ず常温に戻す。焼き色は表面の乾きで決まる。どれも効くとは限らない。"]));

    // ---- tests/proposals-1017.test.ts

    [TestMethod(DisplayName = "返事に、前の文章と同じ文字の並び(漢字・カタカナを含む 8 字)が出たら拾う")]
    public void Carried()
    {
        var r = Style.CarriedPhrases(
            ["今日も足し算というより掛け算だと思う。", "ふつうの返事です。"],
            [("医学史の会話", "それは足し算というより掛け算の話です。"), ("自己記述", "と思います。と思います。")]);
        Assert.AreSequenceEqual(new[] { new Style.Carried(1, "足し算というより", "医学史の会話") }, r);
    }

    [TestMethod(DisplayName = "話し方の物差しに、文と段落の長さのばらつきと読点の率")]
    public void Spread()
    {
        var s = Style.CountStyle("短い。とても長い文がここにあります、読点も、あります。\n\n次の段落。", []);
        Assert.IsGreaterThan(0.3, s.SentenceCv);
        Assert.IsGreaterThan(0.3, s.ParagraphCv);
        Assert.IsGreaterThan(0, s.CommaRate);
        Assert.AreEqual(0, Style.CountStyle("同じ。同じ。", []).SentenceCv);
    }

    // ---- tests/proposals-1129.test.ts

    [TestMethod(DisplayName = "返事の文の冒頭が自己記述の行に近ければ、文字が少し違っても拾う(0d80a74d)")]
    public void NearOpenings()
    {
        var self = "## どう歩くか\n- 二択のまま答える。三つ目を足さない\n- 出典を読んでから言い切る";
        string[] replies =
        [
            "二択で答えるなら、残るのは修復の側です。理由は二つあります。",
            "天気の話をしましょう。",
            "出典を読んでから言い切るのが筋です。",
        ];
        Assert.AreSequenceEqual(
            new[]
            {
                new Style.NearOpeningHit(1, "二択で答えるなら、残るのは修復の側です。", "二択のまま答える。", true),
                new Style.NearOpeningHit(3, "出典を読んでから言い切るのが筋です。", "出典を読んでから言い切る", true),
            },
            Style.NearOpenings(replies, self));
        // 漢字・カタカナの組が 2 つ未満の文は比べない
        Assert.IsEmpty(Style.NearOpenings(["はい、そうです。"], self));
    }
}
