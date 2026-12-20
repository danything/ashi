using Ashi.Legs;
using static Ashi.Tests.Helpers;

namespace Ashi.Tests;

/// <summary>tests/citations.test.ts (localStamp のテストは Core の Time なので写していない)</summary>
[TestClass]
public sealed class CitationsTests
{
    private static string Show(IEnumerable<CitationConflict> cs) =>
        string.Join(" || ", cs.Select(c =>
            $"{c.Authors} [{c.Kind}] " + string.Join(" / ", c.Variants.Select(v => $"{v.Label}: {string.Join(",", v.NoteIds)}"))));

    [TestMethod(DisplayName = "citationConflicts: 同じ著者を、あるノートは査読前、別のノートは採録と書いていたら出す")]
    public void StatusConflict()
    {
        var got = Citations.CitationConflicts(
        [
            new("n1", "Lee と Novak 2025(米国、査読前)によると……"),
            new("n2", "前に査読前と書いたが、Novak の業績一覧では採録が決まっている。"),
            new("n3", "Novak の話は出てこない別のノート。"),
        ]);
        Assert.AreEqual("Novak [status] 査読前: n1 / 採録・出版: n2", Show(got));
    }

    [TestMethod(DisplayName = "citationConflicts: 2 人の組で年が食い違えば出す。1 人だけの「ら」や、同じノートで複数の年を挙げたものは出さない")]
    public void YearConflict()
    {
        var got = Citations.CitationConflicts(
        [
            new("n1", "Lee・Novak 2024 は……"),
            new("n2", "Lee と Novak(2025)では……"),
            new("n3", "Park ら 2019 と、Park ら 2021"),
            new("n4", "Park ら 2020"),
            new("n5", "Ortiz・Brandt 2001"),
            new("n6", "Ortiz・Brandt 2015"),
        ]);
        Assert.AreEqual("Lee・Novak [year] 2024: n1 / 2025: n2", Show(got));
    }

    [TestMethod(DisplayName = "citationConflicts: URL の中の英単語は著者とみなさない")]
    public void UrlWords()
    {
        Assert.IsEmpty(Citations.CitationConflicts(
        [
            new("n1", "Novak 2025、査読前 https://x.example/Research-preprint"),
            new("n2", "https://x.example/Research 2024 に採録"),
        ]));
    }

    [TestMethod(DisplayName = "citationConflicts: 文頭の冠詞は著者とみなさない")]
    public void Articles()
    {
        Assert.IsEmpty(Citations.CitationConflicts(
        [
            new("n1", "The 2021 の報告では査読前とされた"),
            new("n2", "The 2023 に採録された"),
        ]));
    }

    [TestMethod(DisplayName = "trackConflicts: 同じ食い違いが 2 回の内省で続いたら、確かめの問いを 1 本だけ積む。消えたら数え直す")]
    public void TrackConflicts()
    {
        var now = DateTimeOffset.Parse("2026-10-07T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var c = new CitationConflict
        {
            Authors = "Novak",
            Kind = "status",
            Variants = [new("査読前", ["n1"]), new("採録・出版", ["n2"])],
        };
        var store = FreshStore();
        try
        {
            Assert.IsEmpty(Citations.TrackConflicts(store, [c], now));
            var added = Citations.TrackConflicts(store, [c], now);
            Assert.HasCount(1, added);
            Assert.Contains("Novak の論文の査読の状態", added[0]);
            var q = store.Questions().FirstOrDefault(x => x.Text == added[0]);
            Assert.IsNotNull(q);
            Assert.IsTrue(q.Verify);
            Assert.AreEqual("確かめること", q.Theme);
            Assert.IsEmpty(Citations.TrackConflicts(store, [c], now));
            Citations.TrackConflicts(store, [], now);
            var streaks = store.Walk().CitationStreaks;
            Assert.IsNotNull(streaks);
            Assert.IsEmpty(streaks);
        }
        finally
        {
            Directory.Delete(store.Home, true);
        }
    }
}
