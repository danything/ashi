using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/proposals-1011.test.ts のうち、guard・select の関数を直接呼ぶ部分</summary>
[TestClass]
public sealed class Proposals1011GuardTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-11T03:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    [TestMethod(DisplayName = "0.01 刻みで同じ点数なら promised の問いを上に、差があれば点数の順")]
    public void TieGoesToPromised()
    {
        var a = Helpers.Q(x => x with { Id = "a", Interest = 0.8, Importance = 0.8, Feasibility = 0.8 });
        var b = Helpers.Q(x => x with { Id = "b", Interest = 0.8, Importance = 0.8, Feasibility = 0.8, Promised = 1 });
        Assert.AreSequenceEqual(new[] { "b", "a" }, new[] { a, b }.OrderBy(x => x, Select.RankComparer).Select(x => x.Id).ToList());
        var c = Helpers.Q(x => x with { Id = "c", Interest = 1, Importance = 1, Feasibility = 1 });
        Assert.AreSequenceEqual(new[] { "c", "b" }, new[] { b, c }.OrderBy(x => x, Select.RankComparer).Select(x => x.Id).ToList());
        var pick = Select.SelectQuestion(
            [a, b],
            [],
            new Config { ThemeStreakLimit = 3, ThemeWindow = 10, ThemeWindowMax = 3, DetourRate = 0, OwnerShare = 0 },
            () => 0.9,
            Now);
        Assert.AreEqual("b", pick is Choice ch ? ch.Question.Id : "");
    }

    [TestMethod(DisplayName = "確かめの問いに文字の近い、開いた確かめでない問いを近い順に 2 本まで")]
    public void RelatedOpen()
    {
        var v = Helpers.Q(x => x with { Id = "v", Verify = true, Text = "「ゼンメルワイスの二つの病棟の死亡率」は本当か" });
        List<Question> qs =
        [
            v,
            Helpers.Q(x => x with { Id = "r1", Text = "ゼンメルワイスの二つの病棟の死亡率の差はどこから来たか" }),
            Helpers.Q(x => x with { Id = "r2", Text = "まったく関係のない天気の問い" }),
            Helpers.Q(x => x with { Id = "r3", Text = "ゼンメルワイスの病棟の死亡率", Status = "answered" }),
            Helpers.Q(x => x with { Id = "r4", Text = "二つの病棟の死亡率は本当か", Verify = true }),
        ];
        Assert.AreSequenceEqual(new[] { "r1" }, Guard.RelatedOpen(v, qs).Select(x => x.Id).ToList());
        Assert.IsEmpty(Guard.RelatedOpen(qs[1], qs));
    }
}
