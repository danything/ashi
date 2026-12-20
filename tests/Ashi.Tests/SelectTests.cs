using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.Helpers;

namespace Ashi.Tests;

/// <summary>tests/select.test.ts</summary>
[TestClass]
public sealed class SelectTests
{
    private static Config Cfg(double detourRate = 0) => new()
    {
        ThemeStreakLimit = 3,
        ThemeWindow = 10,
        ThemeWindowMax = 3,
        DetourRate = detourRate,
        OwnerShare = 0.5,
    };

    /// <summary>決まった順に値を返すさいころ</summary>
    private static Func<double> Dice(params double[] xs)
    {
        var i = 0;
        return () => xs[i++ % xs.Length];
    }

    /// <summary>歩いた (問いを選んだ) ほうの答えだけを取り出す</summary>
    private static Choice Walked(Selection c) =>
        c as Choice ?? throw new AssertFailedException($"問いを探させた: {((SeedNeeded)c).Seed}");

    private static string SeedOf(Selection c)
    {
        var s = c as SeedNeeded;
        Assert.IsNotNull(s);
        return $"{s.Seed}:{string.Join(",", s.Avoid)}";
    }

    [TestMethod(DisplayName = "score: 歩くほど下がる")]
    public void ScoreDrops()
    {
        Assert.IsGreaterThan(Select.Score(Q(q => q with { Visits = 1 })), Select.Score(Q(q => q with { Visits = 0 })));
        Assert.IsGreaterThan(Select.Score(Q(q => q with { Visits = 3 })), Select.Score(Q(q => q with { Visits = 1 })));
    }

    [TestMethod(DisplayName = "themeStreak: 先頭から同じテーマが続く数")]
    public void ThemeStreak()
    {
        Assert.AreEqual(("a", 2), Select.ThemeStreak(["a", "a", "b", "a"]));
        Assert.AreEqual(((string?)null, 0), Select.ThemeStreak([]));
    }

    [TestMethod(DisplayName = "selectQuestion: 2 回書いた問いの系統が 3 歩続けて出ていなければ、さいころを 1 歩譲る")]
    public void PromiseHandover()
    {
        var own = Q(q => q with { Track = "owner", Interest = 1 });
        var kept = Q(q => q with { Track = "self", Interest = 0, Promised = 2 });
        Choice Pick(params string[] recent) => Walked(Select.SelectQuestion([own, kept], [], Cfg(), Dice(0.1), Time.Now(), recent));
        var c = Pick("owner", "owner", "owner");
        Assert.AreEqual("self", c.Track);
        Assert.AreEqual("promised", c.Reason);
        Assert.AreEqual(kept.Id, Pick("owner", "owner", "owner").Question.Id);
        // 3 歩のうちに一度でも出ていれば、さいころのまま
        Assert.AreEqual(own.Id, Pick("owner", "self", "owner").Question.Id);
        Assert.AreEqual(own.Id, Pick("owner", "owner").Question.Id);
    }

    [TestMethod(DisplayName = "selectQuestion: 系統の中で点の高いものを選ぶ")]
    public void HighestInTrack()
    {
        var hi = Q(q => q with { Interest = 1, Importance = 1 });
        var lo = Q(q => q with { Interest = 0 });
        var c = Walked(Select.SelectQuestion([lo, hi], [], Cfg(), Dice(0.9)));
        Assert.AreEqual(hi.Id, c.Question.Id);
        Assert.AreEqual("score", c.Reason);
        Assert.AreEqual("self", c.Track);
    }

    [TestMethod(DisplayName = "selectQuestion: さいころで先回りの系統を選ぶ")]
    public void DicePicksTrack()
    {
        var own = Q(q => q with { Track = "owner", Interest = 0 });
        var self = Q(q => q with { Track = "self", Interest = 1 });
        Assert.AreEqual(own.Id, Walked(Select.SelectQuestion([own, self], [], Cfg(), Dice(0.1))).Question.Id);
        Assert.AreEqual(self.Id, Walked(Select.SelectQuestion([own, self], [], Cfg(), Dice(0.9))).Question.Id);
    }

    [TestMethod(DisplayName = "selectQuestion: 出た系統が空なら、もう一方には回さず、その系統の問いを探させる")]
    public void EmptyTrackSeeds()
    {
        var self = Q(q => q with { Track = "self" });
        Assert.AreEqual("owner:", SeedOf(Select.SelectQuestion([self], [], Cfg(), Dice(0.1))));
        Assert.AreEqual("self:", SeedOf(Select.SelectQuestion([Q(q => q with { Track = "owner" })], [], Cfg(), Dice(0.9))));
    }

    [TestMethod(DisplayName = "selectQuestion: 同じテーマが上限まで続いたら、そのテーマは選ばない")]
    public void RestingTheme()
    {
        var same = Q(q => q with { Theme = "a", Interest = 1, Importance = 1 });
        var other = Q(q => q with { Theme = "b", Interest = 0 });
        var c = Select.SelectQuestion([same, other], ["a", "a", "a"], Cfg(), Dice(0.9));
        Assert.AreEqual(other.Id, Walked(c).Question.Id);
    }

    [TestMethod(DisplayName = "selectQuestion: 選べるものが無ければ、出た系統の問いを探させる")]
    public void NothingSeeds()
    {
        Assert.AreEqual("self:a", SeedOf(Select.SelectQuestion([Q(q => q with { Theme = "a" })], ["a", "a", "a"], Cfg(), Dice(0.9))));
        Assert.AreEqual("self:", SeedOf(Select.SelectQuestion([Q(q => q with { Status = "answered" })], [], Cfg(), Dice(0.9))));
        Assert.AreEqual("self:", SeedOf(Select.SelectQuestion([Q(q => q with { Status = "parked" })], [], Cfg(), Dice(0.9))));
    }

    [TestMethod(DisplayName = "selectQuestion: 寄り道は一番以外から選ぶ")]
    public void Detour()
    {
        var top = Q(q => q with { Interest = 1, Importance = 1, Feasibility = 1 });
        var a = Q(q => q with { Interest = 0.2 });
        var c = Walked(Select.SelectQuestion([top, a], [], Cfg(detourRate: 1), Dice(0.9, 0, 0)));
        Assert.AreEqual("detour", c.Reason);
        Assert.AreEqual(a.Id, c.Question.Id);
    }

    [TestMethod(DisplayName = "restingThemes: 交互に挟まっても、直近の窓で多いテーマは休ませる")]
    public void RestingWindow()
    {
        // 実際の足どり (2026-09-25): 稼働表が 1 つおきに続き、連続の上限には一度も当たらなかった
        string[] recent = ["稼働表", "睡眠", "稼働表", "年輪", "稼働表", "睡眠", "(問いを探す)", "自律"];
        Assert.AreSequenceEqual(new[] { "稼働表" }, Select.RestingThemes(recent, Cfg()));
        Assert.IsEmpty(Select.RestingThemes(["a", "b", "a"], Cfg()));
    }

    [TestMethod(DisplayName = "restingThemes: 問いを探しただけの歩みは数えず、連続も切らない")]
    public void RestingSkipsSeeding()
    {
        Assert.Contains("a", Select.RestingThemes(["a", "(問いを探す)", "a", "a"], Cfg()));
    }

    [TestMethod(DisplayName = "言い換えの繰り返し(echoes): echoes が 3 以上でまだ歩いていない問いは、点数が低くても 1 回だけ先に歩く")]
    public void Echoes()
    {
        var hi = Q(q => q with { Id = "hi", Interest = 1, Importance = 1 });
        var loop = Q(q => q with { Id = "loop", Interest = 0, Importance = 0, Echoes = 3 });
        var c = Walked(Select.SelectQuestion([hi, loop], [], Cfg(), Dice(0.9)));
        Assert.AreEqual("loop", c.Question.Id);
        Assert.AreEqual("echo", c.Reason);
        // 1 度歩いたら、あとは点数の順
        var walkedOnce = loop with { Visits = 1 };
        Assert.AreEqual("hi", Walked(Select.SelectQuestion([hi, walkedOnce], [], Cfg(), Dice(0.9))).Question.Id);
        // 2 回までは点数どおり
        Assert.AreEqual("hi", Walked(Select.SelectQuestion([hi, loop with { Echoes = 2 }], [], Cfg(), Dice(0.9))).Question.Id);
    }
}
