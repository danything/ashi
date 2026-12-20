using Ashi.Core;

namespace Ashi.Tests;

[TestClass]
public sealed class TimeTests
{
    // 日本時間で確かめる (TZ を変えられないので、Local と同じ変換を Asia/Tokyo で確かめる)
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    [TestMethod(DisplayName = "ISO は Z・オフセット付き・日付だけを JS と同じに読み、ISO でない形は読まない")]
    public void Parse()
    {
        Assert.AreEqual(DateTimeOffset.Parse("2026-11-10T03:00:00Z", System.Globalization.CultureInfo.InvariantCulture), Time.Parse("2026-11-10T03:00:00.000Z"));
        Assert.AreEqual(Time.Parse("2026-11-10T03:00:00Z"), Time.Parse("2026-11-10T12:00:00+09:00"));
        Assert.AreEqual(Time.Parse("2026-11-10T00:00:00Z"), Time.Parse("2026-11-10"));
        Assert.AreEqual(Time.Parse("2026-11-10T03:04:00Z"), Time.Parse("2026-11-10T03:04Z"));
        Assert.IsNull(Time.Parse("きのう"));
        Assert.IsTrue(double.IsNaN(Time.Ms("")));
    }

    [TestMethod(DisplayName = "オフセットの無い日時はローカル時刻として読む (new Date と同じ)")]
    public void ParseLocal()
    {
        var t = Time.Parse("2026-11-10T12:00:00");
        Assert.IsNotNull(t);
        Assert.AreEqual(new DateTime(2026, 11, 10, 12, 0, 0), TimeZoneInfo.ConvertTime(t.Value, TimeZoneInfo.Local).DateTime);
        Assert.AreEqual(t, Time.Parse("2026-11-10 12:00"));
    }

    [TestMethod(DisplayName = "日本時間の日の区切り (UTC の 15 時で日が変わる)")]
    public void LocalDayInTokyo()
    {
        var before = TimeZoneInfo.ConvertTime(DateTimeOffset.Parse("2026-11-10T14:59:00Z", System.Globalization.CultureInfo.InvariantCulture), Tokyo);
        var after = TimeZoneInfo.ConvertTime(DateTimeOffset.Parse("2026-11-10T15:00:00Z", System.Globalization.CultureInfo.InvariantCulture), Tokyo);
        Assert.AreEqual("2026-11-10", before.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Assert.AreEqual("2026-11-11", after.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [TestMethod(DisplayName = "TZ の表が無ければ起動で止める")]
    public void EnsureZone()
    {
        Time.EnsureZone(_ => null);
        Time.EnsureZone(_ => "UTC");
        if (TimeZoneInfo.Local.Id is "UTC" or "Etc/UTC")
            Assert.ThrowsExactly<InvalidOperationException>(() => Time.EnsureZone(_ => "Asia/Tokyo"));
    }

    [TestMethod(DisplayName = "読めない時刻の LocalStamp は先頭 16 字の T を空白に")]
    public void StampFallback() => Assert.AreEqual("2026-11-10 12:00", Time.LocalStamp("2026-11-10T12:00:99x"));
}
