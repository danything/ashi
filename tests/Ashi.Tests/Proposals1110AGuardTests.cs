using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/proposals-1110-a.test.ts のうち、guard の関数を直接呼ぶ部分</summary>
[TestClass]
public sealed class Proposals1110AGuardTests
{
    // 10-27 の海洋の会話 (77df8fdd と 35fc9464) に近い形
    private const string Said = "ワニトカゲギスの仲間は赤い光を出し、ほかの深海魚には見えない波長で獲物を照らす";
    private const string Spot = "ワニトカゲギスの仲間は、ほかの深海魚には見えない赤い光で獲物を照らしている";

    [TestMethod(DisplayName = "片方がもう片方にほぼ含まれる主張は同じ、同じ話題の別の主張は別")]
    public void SameClaim()
    {
        Assert.IsTrue(Guard.SameClaim(Said, Spot));
        Assert.IsTrue(Guard.SameClaim(Spot, Said));
        Assert.IsFalse(Guard.SameClaim(Said, "赤い光は水深 10 m ほどでほとんど吸収される"));
        Assert.IsFalse(Guard.SameClaim(Said, "深海魚の多くは青い光しか見えない目を持っている"));
        // 短すぎる文は比べない
        Assert.IsFalse(Guard.SameClaim("赤い光", "赤い光は水深 10 m で消える"));
    }

    // 11-06 の地質学の会話で、別々の借りになった 2 本 (045fefea と 8844c661)
    private const string Claim = "ジルコン中では Li と Ti はどちらも拡散しやすい(乱れやすい)元素である。";
    private const string Back = "それから、さっき Li と Ti を同じ「乱れやすい」側に並べたのは、記憶で言った雑な並べ方でした。";

    private static string Show(List<(string Retraction, string Original)> pairs) =>
        string.Join(" | ", pairs.Select(p => $"{p.Retraction} => {p.Original}"));

    [TestMethod(DisplayName = "前の発言を取り消す文と、語の重なる元の主張を組にする")]
    public void RetractionPairs()
    {
        Assert.AreEqual($"{Back} => {Claim}", Show(Guard.RetractionPairs([Claim, Back])));
        // 取り消しの文が、いちばん語の重なる主張と組になる
        Assert.AreEqual($"{Back} => {Claim}", Show(Guard.RetractionPairs(["石英の中では酸素の拡散は遅い。", Back, Claim, "ジルコンは風化に強い鉱物である。"])));
    }

    [TestMethod(DisplayName = "語の重なりが少ない文・前の発言を指さない文は組にしない")]
    public void RetractionPairsNone()
    {
        Assert.IsEmpty(Guard.RetractionPairs([Claim, "さっきの海流の話は、記憶で言ったので自信がありません。"]));
        Assert.IsEmpty(Guard.RetractionPairs([Claim, "ジルコンの Li と Ti の濃度は、マグマの温度の目安になる。"]));
    }

    [TestMethod(DisplayName = "組の相手は、どちらの向きからも出る。閉じた相手は出ない")]
    public void GroupMates()
    {
        var a = Helpers.Q(q => q with { Id = "a1", Verify = true });
        var b = Helpers.Q(q => q with { Id = "b1", Verify = true, PairOf = "a1" });
        var c = Helpers.Q(q => q with { Id = "c1", Verify = true, PairOf = "a1", Status = "answered" });
        Assert.AreSequenceEqual(new[] { "b1" }, Guard.GroupMates(a, null, [a, b, c]).Select(x => x.Id).ToArray());
        Assert.AreSequenceEqual(new[] { "a1" }, Guard.GroupMates(b, null, [a, b, c]).Select(x => x.Id).ToArray());
        // 内省の組とも合わせる
        var d = Helpers.Q(q => q with { Id = "d1" });
        Assert.AreSequenceEqual(
            new[] { "b1", "d1" },
            Guard.GroupMates(a, [["a1", "d1"]], [a, b, c, d]).Select(x => x.Id).Order(StringComparer.Ordinal).ToArray());
    }
}
