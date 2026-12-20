using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/proposals-1010.test.ts のうち、guard・citations の関数を直接呼ぶ部分</summary>
[TestClass]
public sealed class Proposals1010GuardTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-10T03:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    [TestMethod(DisplayName = "誌名の一般語(Research など)は著者として数えない")]
    public void GenericWords()
    {
        Assert.IsEmpty(Citations.CitationConflicts([
            new NoteText("n1", "Journal of Consumer Research 2026、査読前"),
            new NoteText("n2", "Journal of Consumer Research 2026 に採録"),
        ]));
    }

    [TestMethod(DisplayName = "足が積んだ確かめの問いが閉じた食い違いは、もう見せない")]
    public void SettledByCheck()
    {
        var c = new CitationConflict
        {
            Authors = "Novak",
            Kind = "status",
            Variants = [new CitationVariant("査読前", ["n1"]), new CitationVariant("採録・出版", ["n2"])],
        };
        Question Check(string status) => Helpers.Q(x => x with
        {
            Text = "Novak の論文の査読の状態が、ノートで食い違っている(…)。どれが正しいか",
            Status = status,
            Via = "citations",
        });
        Assert.HasCount(1, Citations.UnsettledConflicts([c], [Check("open")]));
        Assert.IsEmpty(Citations.UnsettledConflicts([c], [Check("answered")]));
        Assert.HasCount(1, Citations.UnsettledConflicts([c], []));
    }

    [TestMethod(DisplayName = "答えの出たノートで、開いた問いを閉じる。無いノート・閉じた問いには当てない")]
    public void CloseByNote()
    {
        List<Question> qs =
        [
            Helpers.Q(x => x with { Id = "aaaaaaa1" }),
            Helpers.Q(x => x with { Id = "aaaaaaa2", Status = "answered" }),
            Helpers.Q(x => x with { Id = "aaaaaaa3" }),
        ];
        var r = Guard.CloseByNote(qs, JsonNode.Parse("""
            [
              { "question_id": "aaaaaaa1", "note_id": "bbbbbbb1" },
              { "question_id": "aaaaaaa2", "note_id": "bbbbbbb1" },
              { "question_id": "aaaaaaa3", "note_id": "zzzzzzzz" }
            ]
            """), [new Note { Id = "bbbbbbb1" }], Now);
        Assert.AreSequenceEqual(new[] { new QuestionNote("aaaaaaa1", "bbbbbbb1") }, r.Closed);
        Assert.AreEqual("answered", r.Questions[0].Status);
        Assert.AreEqual("bbbbbbb1", r.Questions[0].AnsweredBy);
        Assert.AreEqual("open", r.Questions[2].Status);
    }

    [TestMethod(DisplayName = "借りの台帳は、開いている確かめの問いと、最近閉じたものを足の状態から出す")]
    public void DebtLedger()
    {
        List<Question> qs =
        [
            Helpers.Q(x => x with { Id = "a1", Verify = true, CreatedAt = "2026-10-01T00:00:00Z" }),
            Helpers.Q(x => x with { Id = "a2", Verify = true, Status = "answered", LastVisitedAt = "2026-10-09T00:00:00Z" }),
            Helpers.Q(x => x with { Id = "a3", Verify = true, Status = "answered", LastVisitedAt = "2026-09-01T00:00:00Z" }),
            Helpers.Q(x => x with { Id = "a4" }),
        ];
        var d = Guard.DebtLedger(qs, Now);
        Assert.AreSequenceEqual(new[] { "a1" }, d.Open.Select(x => x.Id).ToList());
        Assert.AreSequenceEqual(new[] { "a2" }, d.Closed.Select(x => x.Id).ToList());
    }
}
