using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/shelf.test.ts のうち、guard の関数を直接呼ぶ部分</summary>
[TestClass]
public sealed class ShelfGuardTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-09-25T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
    private static readonly Config Cfg = new() { MaxNewQuestions = 5, MaxOpenPerTheme = 3 };

    // 2026-09-25 に実際に抱えていた問いから
    private const string Effect =
        "フランスやオーストラリアの「つながらない権利」は、施行後に働き方や連絡の習慣を実際に変えたのか?";
    private const string Effect2 =
        "フランスやオーストラリアの「つながらない権利」は、施行後に時間外の連絡を実際に減らしたのか、調べたデータはあるか。";
    private const string Define =
        "フランスやオーストラリアの「つながらない権利」は、勤務時間外の連絡を法的にどう扱い、どう定義しているのか。";

    private static List<RawQuestion?> Raw(params (string Text, string? Theme)[] xs) =>
        [.. xs.Select(x => (RawQuestion?)new RawQuestion { Text = x.Text, Theme = x.Theme is null ? null : JsonValue.Create(x.Theme) })];

    [TestMethod(DisplayName = "文字がほぼ同じ言い換えは受け取らず、既存の問いの echoes を足す")]
    public void NearDuplicate()
    {
        List<Question> existing = [Helpers.Q(x => x with { Text = Effect, Theme = "労働時間" })];
        var got = Guard.AcceptNewQuestions(Raw((Effect2, "労働時間")), existing, Cfg, null, Now);
        Assert.IsEmpty(got);
        Assert.AreEqual(1, existing[0].Echoes);
    }

    [TestMethod(DisplayName = "話題が同じでも別のことを聞く問い(定義か効果か)は受け取る")]
    public void DifferentQuestion()
    {
        Assert.IsLessThan(0.45, Guard.Jaccard(Guard.Bigrams(Define), Guard.Bigrams(Effect2)));
        var got = Guard.AcceptNewQuestions(Raw((Define, "労働時間")), [Helpers.Q(x => x with { Text = Effect2 })], Cfg, null, Now);
        Assert.HasCount(1, got);
    }

    [TestMethod(DisplayName = "テーマの開いた問いが上限なら受け取らない。出どころを残す")]
    public void ThemeCap()
    {
        List<Question> existing =
        [
            Helpers.Q(x => x with { Theme = "労働時間", Text = "a1" }),
            Helpers.Q(x => x with { Theme = "労働時間", Text = "b2" }),
            Helpers.Q(x => x with { Theme = "労働時間", Text = "c3" }),
        ];
        var got = Guard.AcceptNewQuestions(
            Raw(("労働時間のまったく別の問い", "労働時間"), ("星の名前の由来", "天文")),
            existing, Cfg, null, Now, new QuestionFrom("x", "5yuim"));
        Assert.AreSequenceEqual(
            new[] { "星の名前の由来|x|5yuim" },
            got.Select(x => $"{x.Text}|{x.Source}|{x.Via}").ToList());
    }

    [TestMethod(DisplayName = "similarPairs は同じ系統の近い組を近い順に返し、ほぼ同じ組より下のものも拾う")]
    public void SimilarPairs()
    {
        var pairs = Guard.SimilarPairs([
            Helpers.Q(x => x with { Text = Effect }),
            Helpers.Q(x => x with { Text = Define }),
            Helpers.Q(x => x with { Text = "星の名前の由来" }),
            Helpers.Q(x => x with { Text = Effect2, Track = "owner" }),
        ]);
        Assert.HasCount(1, pairs);
        Assert.IsGreaterThan(0.25, pairs[0].V);
    }

    [TestMethod(DisplayName = "keep に drop を寄せ、テーマを揃え、割れたテーマ名を付け替える。知らない ID は無視")]
    public void ApplyMerges()
    {
        var a = Helpers.Q(x => x with { Id = "a", Theme = "労働時間" });
        var b = Helpers.Q(x => x with { Id = "b", Theme = "労働と時間", Echoes = 2 });
        var c = Helpers.Q(x => x with { Id = "c", Theme = "働く時間の境界" });
        var d = Helpers.Q(x => x with { Id = "d", Theme = "労働時間の定義" });
        var r = Guard.ApplyMerges(
            [a, b, c, d],
            JsonNode.Parse("""[{ "keep": "a", "drop": ["b", "nope", "a"], "theme": "つながらない権利" }]"""),
            JsonNode.Parse("""[{ "from": ["働く時間の境界", "労働時間の定義"], "to": "労働時間" }]"""));
        var by = r.Questions.ToDictionary(x => x.Id);
        Assert.AreEqual("dropped", by["b"].Status);
        Assert.AreEqual("a", by["b"].MergedInto);
        Assert.AreEqual("open", by["a"].Status);
        Assert.AreEqual("つながらない権利", by["a"].Theme);
        Assert.AreEqual(3, by["a"].Echoes);
        Assert.AreSequenceEqual(new[] { "労働時間", "労働時間" }, new[] { by["c"].Theme, by["d"].Theme });
        Assert.AreEqual((1, 2), (r.Merged, r.Renamed));
    }

    [TestMethod(DisplayName = "親をたどって持ち主に行き着く個性の問いを数え、問い探しと記録なしは分からないにする")]
    public void OwnerPull()
    {
        List<Question> qs =
        [
            Helpers.Q(x => x with { Id = "o", Track = "owner" }),
            Helpers.Q(x => x with { Id = "c", Track = "self", ParentId = "o" }),
            // 孫の世代: 親は self だが、祖父が先回りの問い (1 代しか見ずに数え落としていた)
            Helpers.Q(x => x with { Id = "g", Track = "self", ParentId = "c" }),
            Helpers.Q(x => x with { Track = "self", Source = "x", Via = "someone,5yuim" }),
            Helpers.Q(x => x with { Track = "self", Source = "x", Via = "someone" }),
            Helpers.Q(x => x with { Id = "s", Track = "self", Source = "seed" }),
            // 問い探しの子も分からない
            Helpers.Q(x => x with { Track = "self", ParentId = "s", Source = "explore" }),
            Helpers.Q(x => x with { Track = "self" }),
        ];
        Assert.AreEqual((3, 4, 7), Guard.OwnerPull(qs, ["5yuim"]));
    }

    [TestMethod(DisplayName = "親が循環していても止まる")]
    public void OwnerPullCycle()
    {
        List<Question> qs =
        [
            Helpers.Q(x => x with { Id = "a", Track = "self", ParentId = "b" }),
            Helpers.Q(x => x with { Id = "b", Track = "self", ParentId = "a" }),
        ];
        Assert.AreEqual((0, 0, 2), Guard.OwnerPull(qs, []));
    }

    private const string Right =
        "フランスやオーストラリアの「つながらない権利」は、勤務時間外の連絡を法的にどう扱い、どう定義しているのか。";
    private const string Right2 =
        "フランスやオーストラリアの「つながらない権利」は、勤務時間外の連絡を法律でどう扱い、どう定めているのか。";

    [TestMethod(DisplayName = "統合で手放した問いの言い換えは受け取らず、統合先の echoes を足す")]
    public void MergedEcho()
    {
        var keep = Helpers.Q(x => x with { Id = "k", Text = "つながらない権利の効果", Theme = "労働時間" });
        var dropped = Helpers.Q(x => x with { Id = "d", Text = Right, Theme = "労働時間", Status = "dropped", MergedInto = "k" });
        var got = Guard.AcceptNewQuestions(Raw((Right2, "労働時間")), [keep, dropped], Cfg, null, Now);
        Assert.IsEmpty(got);
        Assert.AreEqual(1, keep.Echoes);
    }

    [TestMethod(DisplayName = "答えた問い・棚の問いの言い換えも開き直さない。点数で手放しただけの問いは受け取る")]
    public void ClosedEcho()
    {
        foreach (var status in new[] { "answered", "parked" })
        {
            var closed = Helpers.Q(x => x with { Id = "c", Text = Right, Status = status });
            Assert.IsEmpty(Guard.AcceptNewQuestions(Raw((Right2, null)), [closed], Cfg, null, Now));
            Assert.AreEqual(1, closed.Echoes);
        }
        var trimmed = Helpers.Q(x => x with { Text = Right, Status = "dropped" });
        Assert.HasCount(1, Guard.AcceptNewQuestions(Raw((Right2, null)), [trimmed], Cfg, null, Now));
    }

    [TestMethod(DisplayName = "見たことのないテーマ名でも、近い開いた問いのテーマの枠で数え、名前を揃える")]
    public void NearTheme()
    {
        var full = new[] { 1, 2, 3 }.Select(i => Helpers.Q(x => x with
        {
            Id = $"f{i}",
            Theme = "労働時間",
            Text = $"勤務時間外の連絡とつながらない権利 {string.Concat(Enumerable.Repeat("その", i))}{i}",
        })).ToList();
        // 近いが同じではない (0.32)
        const string near = "つながらない権利を定めた国で、時間外の連絡の賃金はどう扱われるか";
        Assert.IsEmpty(Guard.AcceptNewQuestions(Raw((near, "働く時間の境界")), full, Cfg, null, Now));
        var two = full.Take(2).ToList();
        var got = Guard.AcceptNewQuestions(Raw((near, "働く時間の境界")), two, Cfg, null, Now);
        Assert.HasCount(1, got);
        Assert.AreEqual("労働時間", got[0].Theme);
        // 近い問いが無ければ、新しいテーマのまま
        var sea = Guard.AcceptNewQuestions(Raw(("潮の満ち引きは月だけで決まるのか", "海")), full, Cfg, null, Now);
        Assert.HasCount(1, sea);
        Assert.AreEqual("海", sea[0].Theme);
    }
}
