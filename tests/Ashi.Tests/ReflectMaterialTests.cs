using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.WalkTestsCKit;

namespace Ashi.Tests;

/// <summary>内省の材料 (Ashi の改善案、2026-12-27): 自己記述の字数・台帳の押し出し・自己記述の行・途中の手がかり</summary>
[TestClass]
public sealed class ReflectMaterialTests
{
    private static readonly DateTimeOffset Now = Date("2026-12-27T12:00:00");

    private static async Task<(string Reflect, FakeHead Head)> ReflectOnce(Store store, JsonObject? over = null)
    {
        var w = store.Walk();
        store.SaveWalk(w with { Steps = w.LastReflectStep + 4, SleepingUntil = null });
        var head = new FakeHead(new()
        {
            ["explore"] = _ => Helpers.Explore(),
            ["reflect"] = _ => With(Json.Obj("""{ "diary": "d", "self": "私は寄り道が好きな歩き手で、問いの連鎖を追うのが楽しい。" }"""), over),
        });
        await Step(store, head, Now, 0.99);
        return (head.Calls.First(c => c.Task == "reflect").Prompt, head);
    }

    private static OwnerCorrection C(int i) =>
        new() { Id = $"c{i:0000000}", Text = Distinct(i), At = At($"2026-12-{i + 1:00}T09:00:00") };

    [TestMethod(DisplayName = "自己記述の字数: 節ごとの和が全体になり、上限の判定と同じ数え方")]
    public void MeasureSelf()
    {
        var self = "前置き\n\n## 惹かれること\n寄り道\n### 細かい話\n石畳";
        var s = Guard.MeasureSelf($"\n{self}\n");
        Assert.AreEqual(self.Length, s.Total);
        Assert.AreEqual(s.Total, s.Sections.Sum(x => x.Length));
        Assert.AreSequenceEqual(new[] { "", "惹かれること", "細かい話" }, s.Sections.Select(x => x.Title).ToList());
        Assert.IsNotNull(Guard.AcceptSelf(JsonValue.Create(new string('あ', s.Max))));
        Assert.IsNull(Guard.AcceptSelf(JsonValue.Create(new string('あ', s.Max + 1))));
    }

    [TestMethod(DisplayName = "自己記述の字数を内省に出す")]
    public async Task ReflectShowsSize()
    {
        var store = Helpers.FreshStore("a");
        store.SaveSelf("## 見方\n遠回りの途中で拾ったものを大事にする歩き手\n## 迷い\n急ぐかどうか", Now);
        var (prompt, _) = await ReflectOnce(store);
        Assert.MatchesRegex(@"いまの自己記述は \d+ 字\(上限 4000 字、残り \d+\)。\n節ごと: 見方 \d+ / 迷い \d+", prompt);
    }

    [TestMethod(DisplayName = "台帳の空きが 5 本より少ないとき、押し出される順に ID を並べる。足りていれば何も出さない")]
    public async Task PushedOut()
    {
        Assert.IsEmpty(Guard.PushedOutNext([.. Enumerable.Range(0, 15).Select(C)]));
        List<OwnerCorrection> list = [.. Enumerable.Range(0, 18).Select(C)];
        Assert.AreSequenceEqual(new[] { C(0).Id, C(1).Id, C(2).Id }, Guard.PushedOutNext(list).Select(c => c.Id).ToList());
        // 実際に 5 本置くと、その 3 本が押し出される
        var after = Guard.AddOwnerCorrections(list, Js.JArr(Enumerable.Range(30, 5).Select(Distinct)), Now);
        Assert.AreSequenceEqual(list.Skip(3).Select(c => c.Id).ToList(), after.Take(15).Select(c => c.Id).ToList());

        var store = Helpers.FreshStore("a");
        store.SaveWalk(store.Walk() with { OwnerCorrections = list });
        var (prompt, _) = await ReflectOnce(store);
        Assert.Contains($"台帳の空きはあと 2 本。それを超えて置くと、超えた本数だけ次の順に押し出される: [{C(0).Id}]", prompt);
    }

    [TestMethod(DisplayName = "自分について言ったことが自己記述の行の言い直しなら、行と ID を並べる。ノートも行も無いときだけ根拠なし")]
    public async Task SelfLines()
    {
        const string line = "- 地図の余白に書かれた注記から読み始める癖がある(1a2b3c4d)";
        const string restated = "私は地図の余白の注記から読み始める癖があるんです";
        const string far = "潮位の観測所を巡って貝殻を集めたことがある";
        var got = Guard.SelfLines([restated, far], $"## 癖\n{line}\n- 別の話");
        Assert.AreEqual(line, got[restated].Line);
        Assert.AreSequenceEqual(new[] { "1a2b3c4d" }, got[restated].Ids);
        Assert.IsFalse(got.ContainsKey(far));

        var store = Helpers.FreshStore("a");
        store.SaveSelf($"## 癖\n{line}", Now);
        // 近いノートを引くには、ノートが 1 本は要る
        store.AddNote(new Note { Id = "11111111", Title = "別の話", Theme = "t", QuestionId = "q", Summary = "要約", CreatedAt = At("2026-12-01T09:00:00") }, "本文");
        store.AppendDialogue(new Dialogue { At = At("2026-12-27T09:00:00"), Model = "m", Field = "数学", Takeaway = "t", AboutSelf = [restated, far] });
        var (prompt, _) = await ReflectOnce(store);
        Assert.Contains($"- {restated} → 自己記述の行「{line}」の言い直し(行の中の ID: 1a2b3c4d)", prompt);
        Assert.Contains($"- {far} → 根拠なし", prompt);
    }

    [TestMethod(DisplayName = "途中の手がかり: 内省で問いに結び、その問いを歩く頭に見せる。未歩行の加点は残す")]
    public async Task Clues()
    {
        var store = Helpers.FreshStore();
        var from = Helpers.Q(q => q with { Id = "aaaaaaaa", Text = Distinct(1), Status = "answered" });
        var to = Helpers.Q(q => q with { Id = "bbbbbbbb", Text = Distinct(2), Theme = "u" });
        store.UpdateQuestions(_ => [from, to, Helpers.Q(q => q with { Id = "cccccccc", Text = Distinct(3), Theme = "v", Interest = 1 })]);
        store.AddNote(new Note { Id = "11111111", Title = "題", Theme = "t", QuestionId = from.Id, Summary = "要約", CreatedAt = At("2026-12-01T09:00:00") }, "本文");
        static JsonObject Clue(string q, string n, string text) => new() { ["question_id"] = q, ["note_id"] = n, ["clue"] = text };
        var before = Select.Score(to);
        await ReflectOnce(store, new JsonObject
        {
            ["clues"] = new JsonArray(
                Clue("bbbbbbbb", "11111111", "年代までは分かった"),
                // 元の問い・閉じた問い・無いノートには結ばない
                Clue("aaaaaaaa", "11111111", "x"),
                Clue("bbbbbbbb", "99999999", "x")),
        });
        var q = store.Questions().First(x => x.Id == "bbbbbbbb");
        Assert.HasCount(1, q.Clues ?? []);
        Assert.AreEqual("年代までは分かった", q.Clues![0].Text);
        Assert.AreEqual(before, Select.Score(q));
        var explore = Prompts.ExplorePrompt(q, "score", new WalkContext());
        Assert.Contains("途中の手がかり", explore);
        Assert.Contains("- [11111111] 年代までは分かった", explore);
        // 結び直しは差し替え
        var (again, _) = Guard.LinkClues(store.Questions(), new JsonArray(Clue("bbbbbbbb", "11111111", "場所も分かった")), store.Notes());
        Assert.AreEqual("場所も分かった", again.First(x => x.Id == "bbbbbbbb").Clues!.Single().Text);
    }
}
