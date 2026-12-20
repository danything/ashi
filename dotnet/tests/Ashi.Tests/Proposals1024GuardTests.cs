using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/proposals-1024.test.ts のうち、guard・select の関数を直接呼ぶ部分</summary>
[TestClass]
public sealed class Proposals1024GuardTests
{
    // TS はローカル時刻。前後だけを比べるので UTC に置く
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-24T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    [TestMethod(DisplayName = "書き損じ(埋め草・空の本文)を見分ける")]
    public void BlankNote()
    {
        Assert.IsNotNull(Guard.BlankNote(title: "x", findings: "x"));
        Assert.IsNotNull(Guard.BlankNote(title: "(dummy)", findings: ""));
        Assert.IsNotNull(Guard.BlankNote(title: "題", findings: "短い"));
        Assert.IsNull(Guard.BlankNote(
            title: "題",
            findings: "十分な長さの本文。調べて分かったことと、分からなかったことを書いた文章がここに続いている。"));
        Assert.AreEqual("", Guard.NoteFindings("# x\n\n問い: 何か\n\n\n"));
    }

    [TestMethod(DisplayName = "持ち主への借りは、日を置かず、系統もテーマの休みも待たずに先に確かめる")]
    public void OwnerDebtFirst()
    {
        var debt = Helpers.Q(x => x with { Track = "self", Theme = "確かめること", Verify = true, Source = "chat", CreatedAt = Time.Iso(Now) });
        var own = Helpers.Q(x => x with { Track = "owner", Interest = 1, Importance = 1 });
        var c = Select.SelectQuestion(
            [own, debt],
            ["確かめること", "確かめること", "確かめること"],
            new Config { ThemeStreakLimit = 3, ThemeWindow = 10, ThemeWindowMax = 3, DetourRate = 0, OwnerShare = 0.5 },
            () => 0.1,
            Now) as Choice;
        Assert.IsNotNull(c);
        Assert.AreEqual(debt.Id, c.Question.Id);
        Assert.AreEqual("verify", c.Reason);
    }
}
