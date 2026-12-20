using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/proposals-1110-b.test.ts のうち、guard・select の関数を直接呼ぶ部分</summary>
[TestClass]
public sealed class Proposals1110BGuardTests
{
    // TS は new Date("2026-11-10T12:00:00") (ローカル時刻)。ここで使う関数は時刻の差しか見ない
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    private static Question Q(Func<Question, Question>? over = null) => Helpers.Q(over);

    [TestMethod(DisplayName = "確かめの借りは total にも home にも入れず、本数だけ verify に返す")]
    public void StrangerLandingSkipsDebts()
    {
        List<Question> qs =
        [
            Q(q => q with { Id = "o", Track = "owner", Theme = "確かめること" }),
            Q(q => q with { Track = "self", Theme = "アリの巣", Source = "stranger" }),
            Q(q => q with { Track = "self", Theme = "確かめること", Source = "stranger", Verify = true }),
            Q(q => q with { Track = "self", Theme = "確かめること", Source = "stranger", Verify = true }),
            // 統合で消えた借りは、今までどおりどちらにも数えない
            Q(q => q with { Track = "self", Theme = "確かめること", Source = "stranger", Verify = true, MergedInto = "x" }),
        ];
        Assert.AreEqual((0, 0, 1, 2), Guard.StrangerLanding(qs, []));
    }

    [TestMethod(DisplayName = "歩いた回数から見つからなかった回数を引いて点数にする。下限は 0")]
    public void ScoreSkipsMisses()
    {
        var fresh = Select.Score(Q());
        Assert.AreEqual(fresh, Select.Score(Q(q => q with { Visits = 1, Misses = 1 })), 1e-2);
        Assert.AreEqual(fresh, Select.Score(Q(q => q with { Visits = 2, Misses = 2 })), 1e-2);
        Assert.AreEqual(Select.Score(Q(q => q with { Visits = 1 })), Select.Score(Q(q => q with { Visits = 3, Misses = 2 })), 1e-2);
        // 確かめられた歩みは今までどおり 1 回ごとに −0.12、初めての加点も消える
        Assert.AreEqual(fresh - 0.15 - 0.12, Select.Score(Q(q => q with { Visits = 1 })), 1e-2);
        Assert.AreEqual(fresh - 0.15 - 0.24, Select.Score(Q(q => q with { Visits = 2 })), 1e-2);
        // misses の方が多い記録が残っていても、歩いた回数は負にならない
        Assert.AreEqual(0, Select.WalkedCount(Q(q => q with { Visits = 1, Misses = 3 })));
        Assert.AreEqual(fresh, Select.Score(Q(q => q with { Visits = 1, Misses = 3 })), 1e-2);
    }

    [TestMethod(DisplayName = "点数の内訳に、除いた回数を書く")]
    public void ScoreBreakdownMisses()
    {
        Assert.Contains("まだ歩いていない +0.15", Guard.ScoreBreakdown(Q(q => q with { Visits = 0 })));
        Assert.Contains("歩いた 2 回 −0.24", Guard.ScoreBreakdown(Q(q => q with { Visits = 2 })));
        Assert.Contains("歩いた 2 回はどれも確かめきれなかったので、歩いていない扱い +0.15", Guard.ScoreBreakdown(Q(q => q with { Visits = 2, Misses = 2 })));
        Assert.Contains("歩いた 3 回のうち確かめきれなかった 1 回を除いて 2 回 −0.24", Guard.ScoreBreakdown(Q(q => q with { Visits = 3, Misses = 1 })));
    }

    [TestMethod(DisplayName = "内省の close_by_note は、incomplete のノートを根拠にできない。断ったものを返す")]
    public void CloseByNoteRefusesIncomplete()
    {
        List<Question> qs = [Q(q => q with { Id = "aaaaaaa1" }), Q(q => q with { Id = "aaaaaaa2" })];
        var r = Guard.CloseByNote(
            qs,
            JsonNode.Parse("""[{"question_id":"aaaaaaa1","note_id":"bbbbbbb1"},{"question_id":"aaaaaaa2","note_id":"bbbbbbb2"}]"""),
            [new Note { Id = "bbbbbbb1", Incomplete = true }, new Note { Id = "bbbbbbb2" }],
            Now);
        Assert.AreSequenceEqual(new[] { new QuestionNote("aaaaaaa2", "bbbbbbb2") }, r.Closed);
        Assert.AreSequenceEqual(new[] { new QuestionNote("aaaaaaa1", "bbbbbbb1") }, r.Refused);
        Assert.AreEqual("open", r.Questions[0].Status);
        Assert.IsNull(r.Questions[0].AnsweredBy);
    }

    [TestMethod(DisplayName = "借りの台帳の答えのノートに、incomplete のノートを出さない")]
    public void LedgerSkipsIncompleteNotes()
    {
        static Note N(Func<Note, Note> over) => over(new Note
        {
            Id = "n",
            Title = "題",
            Theme = "t",
            QuestionId = "a1",
            Summary = "",
            CreatedAt = "2026-11-01T00:00:00Z",
        });
        List<Note> notes =
        [
            N(n => n with { Id = "n1", Title = "確かめた" }),
            N(n => n with { Id = "n2", Title = "束ね直し", CreatedAt = "2026-11-05T00:00:00Z", Incomplete = true }),
            N(n => n with { Id = "n3", QuestionId = "a2", CreatedAt = "2026-11-05T00:00:00Z", Incomplete = true }),
        ];
        var latest = Guard.LatestNoteByQuestion(notes);
        Assert.HasCount(1, latest);
        Assert.AreEqual(new NoteRef("n1", "確かめた"), latest["a1"]);
        var ledger = Guard.DebtLedger([Q(q => q with { Id = "a1", Verify = true })], Now, 14, notes).Notes;
        Assert.HasCount(1, ledger);
        Assert.AreEqual(new NoteRef("n1", "確かめた"), ledger["a1"]);
    }

    [TestMethod(DisplayName = "束ねた問いの結果と添えた一行を受け取る。一行は足が切る")]
    public void BatchResultsAndNotes()
    {
        List<Question> sib = [Q(q => q with { Id = "s1", Verify = true }), Q(q => q with { Id = "s2", Verify = true })];
        var raw = new JsonArray
        {
            new JsonObject { ["id"] = "s1", ["result"] = "overstated", ["note"] = "  「現在まで」が\n言い過ぎ  " },
            new JsonObject { ["id"] = "s2", ["result"] = "mostly", ["note"] = "知らない値" },
            new JsonObject { ["id"] = "zz", ["result"] = "overstated", ["note"] = "束ねていない問い" },
            new JsonObject { ["id"] = "s3", ["result"] = "wrong", ["note"] = new string('あ', 500) },
            new JsonObject { ["id"] = "s4", ["result"] = "holds", ["note"] = "" },
            new JsonObject { ["id"] = "s5", ["result"] = "holds", ["note"] = 3 },
        };
        var results = Select.BatchResults(raw, sib);
        Assert.AreSequenceEqual(new[] { KeyValuePair.Create("s1", "overstated") }, results.ToArray());
        var notes = Select.CheckedNotes(raw);
        Assert.AreEqual("「現在まで」が 言い過ぎ", notes["s1"]);
        Assert.HasCount(Select.VerifyNoteMax, notes["s3"]);
        Assert.IsFalse(notes.ContainsKey("s4"));
        Assert.IsFalse(notes.ContainsKey("s5"));
        Assert.IsEmpty(Select.CheckedNotes("x"));
    }
}
