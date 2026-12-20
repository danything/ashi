using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/proposals-1017.test.ts のうち、guard・citations の関数を直接呼ぶ部分</summary>
[TestClass]
public sealed class Proposals1017GuardTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-17T03:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    private static Question Missed() => Helpers.Q(x => x with { Id = "m1", Track = "self", Theme = "植物", Promised = 1 });

    [TestMethod(DisplayName = "同じ系統で選ばれた問いと理由、テーマを休ませていた歩みの数を書く")]
    public void ChoiceStory()
    {
        var r = Guard.MissedPromises(
            ["m1"],
            [Missed()],
            [],
            [
                new TrailStep { QuestionId = "v1", Track = "self", Reason = "verify", Resting = ["植物"] },
                new TrailStep { QuestionId = "o1", Track = "owner", Reason = "score" },
            ]);
        Assert.HasCount(1, r);
        Assert.Contains("個性の系統は 1 歩で、選ばれたのは [v1] 確かめの先回し", r[0].Why);
        Assert.Contains("1 歩はテーマ「植物」を休ませていた", r[0].Why);
    }

    [TestMethod(DisplayName = "その系統がさいころで出なかったなら、そう書く")]
    public void DiceMissed()
    {
        var r = Guard.MissedPromises(["m1"], [Missed()], [], [new TrailStep { QuestionId = "o1", Track = "owner", Reason = "score" }]);
        Assert.HasCount(1, r);
        Assert.Contains("系統のさいころで個性が出なかった", r[0].Why);
    }

    [TestMethod(DisplayName = "閉じた借りと、歩いた開いた問いに答えのノートを添える")]
    public void LedgerNotes()
    {
        List<Note> notes =
        [
            new() { Id = "n1", Title = "揺らす刺激", Theme = "t", QuestionId = "d1", Summary = "", CreatedAt = "2026-10-10T00:00:00Z" },
            new() { Id = "n2", Title = "見つからなかった", Theme = "t", QuestionId = "o1", Summary = "", CreatedAt = "2026-10-11T00:00:00Z" },
        ];
        var d = Guard.DebtLedger(
            [Helpers.Q(x => x with { Id = "d1", Verify = true, Status = "answered", LastVisitedAt = "2026-10-16T00:00:00Z" })],
            Now,
            14,
            notes);
        Assert.IsTrue(d.Notes.TryGetValue("d1", out var n1));
        Assert.AreEqual("n1", n1.Id);
        // openList (prompts 組) の確かめは写していない
    }

    [TestMethod(DisplayName = "一緒に歩く組は開いた問いだけの 2〜4 本、組の相手を引く")]
    public void Groups()
    {
        List<Question> qs =
        [
            Helpers.Q(x => x with { Id = "a" }),
            Helpers.Q(x => x with { Id = "b" }),
            Helpers.Q(x => x with { Id = "c", Status = "answered" }),
            Helpers.Q(x => x with { Id = "d" }),
        ];
        var groups = Guard.AcceptGroups(JsonNode.Parse("""[{ "ids": ["a", "b", "c", "a"] }, { "ids": ["d"] }, { "ids": "x" }]"""), qs);
        Assert.HasCount(1, groups);
        Assert.AreSequenceEqual(new[] { "a", "b" }, groups[0]);
        Assert.AreSequenceEqual(new[] { "b" }, Guard.GroupMates(qs[0], groups, qs).Select(x => x.Id).ToList());
    }

    [TestMethod(DisplayName = "見立ての付け直しは開いた問いだけ、0〜1 に丸め、回数を数える")]
    public void Reestimate()
    {
        var r = Guard.ApplyReestimates(
            [Helpers.Q(x => x with { Id = "a", Feasibility = 0.35 }), Helpers.Q(x => x with { Id = "b", Status = "answered" })],
            JsonNode.Parse("""
                [
                  { "question_id": "a", "interest": 0.7, "importance": 0.8, "feasibility": 1.4, "why": "ノートで読めた" },
                  { "question_id": "b", "interest": 1, "importance": 1, "feasibility": 1, "why": "" }
                ]
                """));
        Assert.AreEqual(1, r.Questions[0].Feasibility);
        Assert.AreEqual(1, r.Questions[0].Reestimated);
        Assert.AreSequenceEqual(new[] { "a" }, r.Changed.Select(c => c.Id).ToList());
    }

    [TestMethod(DisplayName = "食い違いの決着は一覧から外す")]
    public void Settled()
    {
        var c = new CitationConflict { Authors = "Santoro・Broockman", Kind = "year", Variants = [] };
        Assert.IsEmpty(Citations.UnsettledConflicts(
            [c],
            [],
            new Dictionary<string, SettledConflict> { ["year:Santoro・Broockman"] = new() { Verdict = "別の論文" } }));
    }
}
