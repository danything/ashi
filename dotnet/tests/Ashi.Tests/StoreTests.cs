using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Tests;

[TestClass]
public sealed partial class StoreTests
{
    [GeneratedRegex("\"(id|createdAt)\": \"[^\"]*\"")]
    private static partial Regex Varying();

    private static string Files(Store s)
    {
        var o = new JsonObject();
        void Walk(string rel)
        {
            var dir = Path.Combine(s.Home, rel);
            foreach (var p in Directory.GetFileSystemEntries(dir).Order(StringComparer.Ordinal))
            {
                var r = (rel == "" ? "" : rel + "/") + Path.GetFileName(p);
                if (Directory.Exists(p))
                {
                    o[r + "/"] = null;
                    Walk(r);
                }
                else o[r] = Varying().Replace(File.ReadAllText(p), "\"$1\": \"*\"");
            }
        }
        Walk("");
        return o.ToJsonString();
    }

    [TestMethod(DisplayName = "init は Bun 版と同じファイルを作る")]
    public void InitMatchesBun()
    {
        var expected = (JsonObject)Golden.Read("core/init.json");
        foreach (var (k, v) in expected.ToList())
            if (v is JsonValue) expected[k] = Varying().Replace(v.GetValue<string>(), "\"$1\": \"*\"");
        var s = Helpers.FreshStore("最初の問い");
        Assert.AreEqual(expected.ToJsonString(), Files(s));
    }

    [TestMethod(DisplayName = "読んで書き戻しても中身が変わらない (知らない項目も残す)")]
    public void RoundTrip()
    {
        var s = Helpers.FreshStore("問い");
        var path = Path.Combine(s.Home, "questions.json");
        var arr = JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        arr[0]!["future"] = new JsonObject { ["x"] = 1 };
        arr[0]!["searched"] = new JsonArray("a");
        File.WriteAllText(path, Json.StringifyPretty(arr) + "\n");
        var before = File.ReadAllText(path);
        s.SaveQuestions(s.Questions());
        Assert.AreEqual(before, File.ReadAllText(path));
    }

    [TestMethod(DisplayName = "track の無い古い問いは self")]
    public void LegacyTrack()
    {
        var s = Helpers.FreshStore();
        File.WriteAllText(Path.Combine(s.Home, "questions.json"), """[{"id":"aaaaaaaa","text":"t","theme":"x","interest":0.5,"importance":0.5,"feasibility":0.5,"status":"open","visits":0,"createdAt":"2026-01-01T00:00:00.000Z"}]""");
        Assert.AreEqual("self", s.Questions()[0].Track);
    }

    [TestMethod(DisplayName = "日が変わったら予算を 0 から数え、前の日を履歴に残す")]
    public void Budget()
    {
        var s = Helpers.FreshStore();
        s.Charge("2026-01-01", new Usage { InputTokens = 10, OutputTokens = 5, CostUsd = 0.25 }, step: true);
        s.Charge("2026-01-01", new Usage { InputTokens = 1, OutputTokens = 1, CostUsd = 0.25 });
        var b = s.Budget("2026-01-01");
        Assert.AreEqual(0.5, b.SpentUsd, 1e-9);
        Assert.AreEqual(1, b.Steps);
        Assert.AreEqual(0, s.Budget("2026-01-02").SpentUsd);
        s.Charge("2026-01-02", new Usage { CostUsd = 0.1 });
        var hist = s.BudgetHistory();
        Assert.HasCount(1, hist);
        Assert.AreEqual("2026-01-01", hist[0].Day);
    }

    [TestMethod(DisplayName = "ID でないものからパスを組まない")]
    public void Ids()
    {
        var s = Helpers.FreshStore();
        Assert.IsNull(s.NoteBody("../ashi.json"));
        Assert.IsNull(s.SourceBody("ABCDEFGH"));
        Assert.IsTrue(Store.IsId("0123abcd"));
        Assert.IsFalse(Store.IsId("0123abcd\n"));
    }

    [TestMethod(DisplayName = "歩きの錠は 1 プロセスだけ")]
    public void Lock()
    {
        var s = Helpers.FreshStore();
        var (l, _) = s.LockWalking();
        Assert.IsNotNull(l);
        // 同じプロセスの錠は取り直せる (落ちたプロセスの残りと同じ扱い)
        var (again, _) = s.LockWalking();
        Assert.IsNotNull(again);
        File.WriteAllText(Path.Combine(s.Home, "walk.lock"), "1");
        var (held, by) = s.LockWalking();
        if (OperatingSystem.IsLinux())
        {
            Assert.IsNull(held);
            Assert.AreEqual(1, by);
        }
        l.Release();
    }

    [TestMethod(DisplayName = "リセットは消さずに archive へ移し、地図と設定は残す")]
    public void Reset()
    {
        var s = Helpers.FreshStore("問い");
        s.SaveOwner("# 地図\n");
        s.AppendDiary("2026-01-01", "日記");
        s.Log("walked");
        var dir = s.ResetLearning(new DateTimeOffset(2026, 1, 2, 3, 4, 5, 6, TimeSpan.Zero));
        Assert.AreEqual("archive/2026-01-02T03-04-05-006Z", dir);
        Assert.IsTrue(File.Exists(Path.Combine(s.Home, dir, "questions.json")));
        Assert.IsTrue(Directory.Exists(Path.Combine(s.Home, dir, "diary")));
        Assert.IsEmpty(s.Questions());
        Assert.AreEqual("# 地図\n", s.Owner());
        Assert.AreEqual(Store.DefaultSelf, s.Self());
        Assert.AreEqual("reset", s.RecentLog(1)[0].Raw["event"]!.GetValue<string>());
    }

    [TestMethod(DisplayName = "前の版の設定を一度だけ取り込む")]
    public void ImportLegacy()
    {
        var s = Helpers.FreshStore();
        var env = new Dictionary<string, string> { ["ASHI_CONFIG"] = """{"maxStepsPerDay":7,"budget":{"stepUsd":0.1}}""" };
        var r = s.ImportLegacyConfig(k => env.GetValueOrDefault(k));
        Assert.IsNotNull(r);
        Assert.AreEqual("imported", r.Value.Result);
        Assert.AreEqual(7, s.Config().MaxStepsPerDay);
        Assert.AreEqual(0.1, s.Config().Budget.StepUsd);
        Assert.AreEqual(2, s.Config().Budget.DailyUsd);
        var again = s.ImportLegacyConfig(k => env.GetValueOrDefault(k));
        Assert.IsNotNull(again);
        Assert.AreEqual("ignored", again.Value.Result);
        Assert.IsNull(s.ImportLegacyConfig(_ => null));
    }
}
