using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/decisions-1111.test.ts のうち、guard・select の関数を直接呼ぶ部分 (持ち主が任せた 4 つの判断、2026-11-11)</summary>
[TestClass]
public sealed class Decisions1111GuardTests
{
    // TS はローカル時刻で書いているが、比べるのは前後だけなので UTC に置く
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-11T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    private static string At(string local) => Time.Iso(DateTimeOffset.Parse(local + "Z", System.Globalization.CultureInfo.InvariantCulture));

    private static readonly Config Cfg = new()
    {
        ThemeStreakLimit = 3,
        ThemeWindow = 10,
        ThemeWindowMax = 3,
        DetourRate = 0,
        OwnerShare = 0.5,
    };

    [TestMethod(DisplayName = "さいころの系統に歩ける問いが無くても、持ち主への借りを先に歩く")]
    public void DebtFirst()
    {
        var debt = Helpers.Q(x => x with { Track = "self", Theme = "確かめること", Verify = true, Source = "chat", CreatedAt = Time.Iso(Now) });
        // さいころは owner (0.1 < 0.5)。owner の系統には問いが 1 本も無い
        var c = Select.SelectQuestion([debt], [], Cfg, () => 0.1, Now);
        var choice = c as Choice;
        Assert.IsNotNull(choice);
        Assert.AreEqual(debt.Id, choice.Question.Id);
        Assert.AreEqual("self", choice.Track);
        Assert.AreEqual("verify", choice.Reason);
    }

    [TestMethod(DisplayName = "系統の問いが全部休みでも、次の一歩に 2 回書いた問いを歩く")]
    public void PromisedEvenResting()
    {
        var promised = Helpers.Q(x => x with { Track = "owner", Theme = "休み", Promised = 2 });
        var other = Helpers.Q(x => x with { Track = "owner", Theme = "休み", Interest = 1 });
        var c = Select.SelectQuestion([other, promised], ["休み", "休み", "休み"], Cfg, () => 0.1, Now) as Choice;
        Assert.IsNotNull(c);
        Assert.AreEqual(promised.Id, c.Question.Id);
        Assert.AreEqual("owner", c.Track);
        Assert.AreEqual("promised", c.Reason);
    }

    [TestMethod(DisplayName = "先に回すものが無ければ、これまでどおりその系統の問いを探させる")]
    public void SeedWhenNothing()
    {
        var resting = Helpers.Q(x => x with { Track = "owner", Theme = "休み" });
        // もう一方の系統の問い・歩いたことのある借りでは、問い探しは止まらない
        var walkedDebt = Helpers.Q(x => x with { Track = "self", Theme = "確かめること", Verify = true, Source = "chat", Visits = 1 });
        var self = Helpers.Q(x => x with { Track = "self", Interest = 1 });
        var c = Select.SelectQuestion([resting, walkedDebt, self], ["休み", "休み", "休み"], Cfg, () => 0.1, Now) as SeedNeeded;
        Assert.IsNotNull(c);
        Assert.AreEqual("owner", c.Seed);
        Assert.AreSequenceEqual(new[] { "休み" }, c.Avoid);
    }

    private static List<OwnerCorrection> Ledger() =>
    [
        new() { Id = "f1", Text = "締め切りの数え方", At = At("2026-10-27T09:00:00") },
        new() { Id = "f2", Text = "同じ話の言い換え", At = At("2026-11-02T09:00:00") },
        new() { Id = "v1", Text = "足が確かめて外れていた", At = At("2026-11-03T09:00:00"), QuestionId = "q1" },
        new() { Id = "a1", Text = "聞かれた件は合っていた", At = At("2026-11-04T09:00:00"), Kind = "answer" },
        new() { Id = "d1", Text = "もう渡した", At = At("2026-10-20T09:00:00"), DeliveredAt = At("2026-11-09T10:00:00") },
    ];

    [TestMethod(DisplayName = "話す画面に出す数は、まだ伝えていない訂正だけ(確かめた答えと渡したものは数えない)")]
    public void UnsaidFixesCount()
    {
        var ledger = Ledger();
        Assert.AreEqual((3, (string?)At("2026-10-27T09:00:00")), Guard.UnsaidFixes(ledger));
        Assert.AreEqual((0, (string?)null), Guard.UnsaidFixes(null));
        Assert.AreEqual((0, (string?)null), Guard.UnsaidFixes(ledger.Skip(3).ToList()));
    }

    [TestMethod(DisplayName = "持ち主が画面で読んだ印は、話して渡した印と区別する")]
    public void ReadMark()
    {
        var ledger = Ledger();
        var read = Guard.MarkDelivered(ledger, new JsonArray("f1"), Now, "read");
        Assert.AreSequenceEqual(new[] { "f1" }, read.Delivered);
        var f1 = read.Ledger.Find(c => c.Id == "f1");
        Assert.IsNotNull(f1);
        Assert.AreEqual(Time.Iso(Now), f1.DeliveredAt);
        Assert.AreEqual("read", f1.DeliveredBy);
        var told = Guard.MarkDelivered(ledger, new JsonArray("f1"), Now);
        Assert.IsNull(told.Ledger.Find(c => c.Id == "f1")?.DeliveredBy);
    }

    [TestMethod(DisplayName = "取り下げられるのは内省が自分で書いた、まだ渡していないものだけ")]
    public void Withdraw()
    {
        var ledger = Ledger();
        var output = Guard.WithdrawCorrections(ledger, new JsonArray("f2", "v1", "a1", "d1", "zzzz", 3));
        Assert.AreSequenceEqual(new[] { "f2" }, output.Withdrawn.Select(c => c.Id).ToList());
        // 足が確かめた訂正・答えは、頭には外せない
        Assert.AreSequenceEqual(new[] { "v1", "a1" }, output.Refused);
        Assert.AreSequenceEqual(new[] { "f1", "v1", "a1", "d1" }, output.Ledger.Select(c => c.Id).ToList());
        Assert.IsEmpty(Guard.WithdrawCorrections(ledger, "f2").Withdrawn);
        Assert.IsEmpty(Guard.WithdrawCorrections(null, new JsonArray("f2")).Ledger);
    }
}
