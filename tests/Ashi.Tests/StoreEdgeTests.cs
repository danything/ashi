using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Tests;

[TestClass]
public sealed class StoreEdgeTests
{
    private static ChatEntry Chat(string at) => new() { At = at, By = "owner", Question = "q" + at, Reply = "r" + at };

    [TestMethod(DisplayName = "chatsAround は生まれた返事を先に取り、残りを後の返事の新しいほうから埋める (古い順)")]
    public void ChatsAround()
    {
        var s = Helpers.FreshStore();
        foreach (var at in new[] { "2026-01-01", "2026-01-02", "2026-01-03", "2026-01-04", "2026-01-05", "2026-01-06" })
            s.AppendChat(Chat(at));
        var r = s.ChatsAround(["2026-01-02", "2026-01-04"], 3).Select(c => c.At).ToList();
        Assert.AreSequenceEqual(new[] { "2026-01-02", "2026-01-04", "2026-01-06" }, r);
        Assert.IsEmpty(s.ChatsAround([], 3));
        Assert.IsEmpty(s.ChatsAround(["2026-01-02"], 0));
    }

    [TestMethod(DisplayName = "walk.json に無い項目は空の既定で埋め、書きかけの jsonl の行は飛ばす")]
    public void WalkAndTail()
    {
        var s = Helpers.FreshStore();
        File.WriteAllText(Path.Combine(s.Home, "walk.json"), """{"steps":3}""");
        var w = s.Walk();
        Assert.AreEqual(3, w.Steps);
        Assert.IsEmpty(w.RecentThemes);
        Assert.AreEqual("", w.CoreHash);
        s.Log("a");
        File.AppendAllText(Path.Combine(s.Home, "log.jsonl"), "{\"at\":\"x\",\"ev\n");
        s.Log("b", new JsonObject { ["at"] = "上書き", ["n"] = 1 });
        var log = s.RecentLog(10);
        Assert.AreSequenceEqual(new[] { "b", "a" }, log.Select(l => l.Event).ToArray());
        // data の at は足の時刻より後に書くので、TS の { at, event, ...data } と同じく data が勝つ
        Assert.AreEqual("上書き", log[0].At);
    }

    [TestMethod(DisplayName = "長い jsonl も、末尾から数えた行が全部読むのと同じになる")]
    public void LongTail()
    {
        var s = Helpers.FreshStore();
        // 1 行およそ 3 KB で 1.5 MB。読む切れ目が行や文字の途中に来る
        File.WriteAllLines(Path.Combine(s.Home, "log.jsonl"), Enumerable.Range(0, 500).Select(i => $$"""{"event":"{{i}}","text":"{{new string('あ', 900 + i % 7)}}"}"""));
        foreach (var n in new[] { 1, 12, 300, 1000 })
            Assert.AreSequenceEqual(Enumerable.Range(0, 500).Reverse().Take(n).Select(i => $"{i}").ToArray(), s.RecentLog(n).Select(l => l.Event).ToArray());
    }

    [TestMethod(DisplayName = "絵文字・書式の字は \\u で書くが、読み戻すと同じ文字")]
    public void Emoji()
    {
        var s = Helpers.FreshStore("問い 😀\u200d\u2028");
        var raw = File.ReadAllText(Path.Combine(s.Home, "questions.json"));
        Assert.Contains("\\uD83D\\uDE00", raw);
        Assert.AreEqual("問い 😀\u200d\u2028", s.Questions()[0].Text);
        Assert.AreEqual("問い 😀\u200d\u2028", JsonNode.Parse(raw)![0]!["text"]!.GetValue<string>());
    }

    [TestMethod(DisplayName = "自己記述の最初の書き直しでは、それまでの版も積む")]
    public void SelfHistory()
    {
        var s = Helpers.FreshStore();
        s.SaveSelf("一つめ\n");
        File.Delete(Path.Combine(s.Home, "self-history.jsonl"));
        s.SaveSelf("二つめ\n");
        Assert.AreSequenceEqual(new[] { "一つめ\n", "二つめ\n" }, s.SelfHistory().Select(v => v.Text).ToArray());
    }
}
