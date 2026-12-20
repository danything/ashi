using System.Globalization;
using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/decisions-1111.test.ts のうち、step (walk.ts) を通す部分 (内省の訂正の取り下げ)</summary>
[TestClass]
public sealed class Decisions1111WalkTests
{
    public TestContext TestContext { get; set; } = null!;

    // TS はローカル時刻で書いているが、比べるのは前後だけなので UTC に置く (Decisions1111GuardTests と同じ)
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-11T12:00:00Z", CultureInfo.InvariantCulture);

    private static string At(string local) => Time.Iso(DateTimeOffset.Parse(local + "Z", CultureInfo.InvariantCulture));

    private static JsonObject ReflectAnswer(JsonObject? over = null)
    {
        var o = Json.Obj("""
            {
              "diary": "d",
              "self": "私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。",
              "next_steps": [],
              "bridge_ideas": [],
              "proposals": [],
              "posts": [],
              "merges": [],
              "themes": [],
              "owner_corrections": [],
              "withdrawn_corrections": []
            }
            """);
        if (over is not null)
            foreach (var (k, v) in over.ToList()) o[k] = v?.DeepClone();
        return o;
    }

    /// <summary>1 歩歩いて内省まで進め、内省に渡したプロンプトを返す</summary>
    private async Task<string> ReflectOnce(Store store, JsonObject? over = null)
    {
        var w = store.Walk();
        store.SaveWalk(w with { Steps = w.LastReflectStep + 4, SleepingUntil = null });
        var head = new FakeHead(new()
        {
            ["profile"] = _ => Json.Obj("""{ "owner": "# 持ち主の興味の地図", "new_questions": [] }"""),
            ["explore"] = _ => Helpers.Explore(),
            ["reflect"] = _ => ReflectAnswer(over),
        });
        await Walking.Step(new WalkLegs { Store = store, Head = head, Tools = [], Now = () => Now, Rng = () => 0.99, Env = _ => null }, TestContext.CancellationToken);
        var prompt = head.Calls.FirstOrDefault(c => c.Task == "reflect")?.Prompt;
        Assert.IsNotNull(prompt);
        return prompt;
    }

    [TestMethod(DisplayName = "訂正は話題が合うときに話すまま、あることを足が見せ、重なりは内省が取り下げられる / 内省に印を見せ、取り下げたものを外してから、まとめ直した文を積む")]
    public async Task ReflectWithdrawsThenAdds()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with
        {
            OwnerCorrections =
            [
                new() { Id = "f1", Text = "ブドウ糖の研究は追試で再現しなかったと言い損ねた", At = At("2026-10-27T09:00:00") },
                new() { Id = "f2", Text = "ブドウ糖の研究が追試で再現しなかったことを言い損ねている", At = At("2026-11-02T09:00:00") },
                new() { Id = "v1", Text = "時差の数字は足が確かめて外れていた", At = At("2026-11-03T09:00:00"), QuestionId = "q1" },
                new()
                {
                    Id = "r1",
                    Text = "画面で読んでもらった訂正",
                    At = At("2026-11-01T09:00:00"),
                    DeliveredAt = At("2026-11-10T09:00:00"),
                    DeliveredBy = "read",
                },
            ],
        });
        var prompt = await ReflectOnce(store, new JsonObject
        {
            ["withdrawn_corrections"] = new JsonArray("f1", "f2", "v1"),
            // 取り下げた 2 本とほぼ同じ文でも、外した後なので積める
            ["owner_corrections"] = new JsonArray("ブドウ糖の研究は追試で再現しなかったと言い損ねた。"),
        });
        Assert.Contains("[v1] (足が確かめた訂正)", prompt);
        Assert.Contains("[r1] (持ち主が画面で読んだ)", prompt);
        Assert.Contains("withdrawn_corrections に ID を書けば", prompt);
        Assert.Contains("持ち主が訂正を聞きたいと言ったとき", prompt);

        var after = store.Walk().OwnerCorrections ?? [];
        var pending = Guard.PendingCorrections(after);
        var ids = pending.Select(c => c.Id).ToList();
        Assert.DoesNotContain("f1", ids);
        Assert.DoesNotContain("f2", ids);
        Assert.Contains("v1", ids);
        Assert.HasCount(2, pending);
        Assert.AreEqual("ブドウ糖の研究は追試で再現しなかったと言い損ねた。", pending[^1].Text);
        // 内省で一度見せた「渡したもの」は落とす
        Assert.DoesNotContain("r1", after.Select(c => c.Id));
        var log = store.RecentLog(10).FirstOrDefault(e => e.Event == "corrections-withdrawn");
        Assert.IsNotNull(log);
        Assert.AreSequenceEqual(new[] { "f1", "f2" }, log["withdrawn"]!.AsArray().Select(c => c!["id"]!.GetValue<string>()).ToArray());
        Assert.AreSequenceEqual(new[] { "v1" }, log["refused"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray());
    }

    [TestMethod(DisplayName = "訂正は話題が合うときに話すまま、あることを足が見せ、重なりは内省が取り下げられる / 取り下げが無ければ、台帳もログも変わらない")]
    public async Task NoWithdrawNoChange()
    {
        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with
        {
            OwnerCorrections = [new() { Id = "f1", Text = "言い損ねたこと", At = At("2026-10-27T09:00:00") }],
        });
        await ReflectOnce(store);
        Assert.AreSequenceEqual(new[] { "f1" }, (store.Walk().OwnerCorrections ?? []).Select(c => c.Id).ToArray());
        Assert.DoesNotContain("corrections-withdrawn", store.RecentLog(10).Select(e => e.Event));
    }
}
