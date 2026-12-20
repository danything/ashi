using Ashi.Core;
using static Ashi.Tests.Helpers;

namespace Ashi.Tests;

[TestClass]
public sealed class MapTests
{
    private static ThoughtMap Build()
    {
        List<Question> qs =
        [
            Q(q => q with { Id = "s1", Track = "self", Theme = "労働時間", CreatedAt = "2026-09-25T01:00:00Z", Source = "x", Via = "5yuim", Text = "つながらない権利は時間外の連絡をどう扱うか" }),
            Q(q => q with { Id = "o1", Track = "owner", Theme = "稼働表", CreatedAt = "2026-09-25T02:00:00Z", ParentId = "s1", Source = "explore", Text = "稼働表は偽装請負の証拠になるか" }),
            Q(q => q with { Id = "s2", Track = "self", Theme = "労働時間", CreatedAt = "2026-09-25T03:00:00Z", Source = "chat", Text = "つながらない権利は時間外の連絡を減らしたか" }),
        ];
        List<Note> notes = [new Note { Id = "n1", Title = "稼働表のノート", Theme = "稼働表", QuestionId = "o1", Summary = "", CreatedAt = "2026-09-25T02:30:00Z" }];
        return Map.BuildThoughtMap(qs, notes, [], ["5yuim"]);
    }

    private static List<string> Kinds(ThoughtMap map, string a, string b) =>
        map.Links.Where(l => l.Source == a && l.Target == b).Select(l => l.Kind).ToList();

    [TestMethod(DisplayName = "つながりの地図: 個性から先回りへ生まれた問いは橋渡しの線")]
    [Ignore("guard 待ち")]
    public void Bridge() => Assert.AreSequenceEqual(new[] { "bridge" }, Kinds(Build(), "q:s1", "q:o1"));

    [TestMethod(DisplayName = "つながりの地図: 歩いてノートを書いた線")]
    [Ignore("guard 待ち")]
    public void NoteLink() => Assert.AreSequenceEqual(new[] { "note" }, Kinds(Build(), "q:o1", "n:n1"));

    [TestMethod(DisplayName = "つながりの地図: 持ち主の X と対話は、持ち主の点から出どころを通ってつながる")]
    [Ignore("guard 待ち")]
    public void Origins()
    {
        var map = Build();
        Assert.AreSequenceEqual(new[] { "origin" }, Kinds(map, "o:x:5yuim", "q:s1"));
        Assert.AreSequenceEqual(new[] { "origin" }, Kinds(map, "owner", "o:x:5yuim"));
        Assert.AreSequenceEqual(new[] { "origin" }, Kinds(map, "owner", "o:chat"));
    }

    [TestMethod(DisplayName = "つながりの地図: 文字の近い問いはゆるい連想の線で、遅いほうの時刻")]
    [Ignore("guard 待ち")]
    public void Near()
    {
        var near = Build().Links.Find(l => l.Kind == "near");
        Assert.IsNotNull(near);
        Assert.AreEqual("q:s1", near.Source);
        Assert.AreEqual("q:s2", near.Target);
        Assert.AreEqual("2026-09-25T03:00:00Z", near.At);
    }
}
