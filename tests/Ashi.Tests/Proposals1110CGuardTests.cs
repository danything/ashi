using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/proposals-1110-c.test.ts のうち、guard の関数を直接呼ぶ部分</summary>
[TestClass]
public sealed class Proposals1110CGuardTests
{
    // TS はローカル時刻で書いて toISOString する。ここで使う関数は時刻の前後と差しか見ないので、UTC で同じ並びにする
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    private static string At(string local) =>
        Time.Iso(DateTimeOffset.Parse(local + "Z", System.Globalization.CultureInfo.InvariantCulture));

    private static string Distinct(int i) =>
        string.Concat(Enumerable.Range(0, 12).Select(k => char.ConvertFromUtf32(0x4e00 + i * 50 + k)));

    [TestMethod(DisplayName = "印を付ける・落とす・数える(足の関数)")]
    public void MarkDropCount()
    {
        List<OwnerCorrection> ledger =
        [
            new() { Id = "p1", Text = "まだ", At = At("2026-11-03T09:00:00") },
            new() { Id = "d1", Text = "渡した", At = At("2026-11-02T09:00:00"), DeliveredAt = At("2026-11-09T10:00:00") },
        ];
        // 渡したものにもう一度印を付けない (渡した時刻を書き換えない)
        var again = Guard.MarkDelivered(ledger, new JsonArray { "d1", "p1", 3 }, Now);
        Assert.AreSequenceEqual(new[] { "p1" }, again.Delivered);
        Assert.AreEqual(At("2026-11-09T10:00:00"), again.Ledger.First(c => c.Id == "d1").DeliveredAt);
        Assert.IsEmpty(Guard.MarkDelivered(ledger, "p1", Now).Delivered);
        // 内省で見せたものだけ落とす。見せた後に渡ったもの (d2) は次の内省まで残す
        Assert.AreSequenceEqual(
            new[] { "p1", "d2" },
            Guard.DropShownDelivered([.. ledger, new() { Id = "d2", Text = "後で渡した", At = "", DeliveredAt = "x" }], ["d1", "p1"])
                .Select(c => c.Id).ToArray());
        var h = Guard.OwnerHandoffs(
            ledger,
            [
                new ChatEntry { At = At("2026-11-09T10:00:00") },
                new ChatEntry { At = At("2026-11-08T13:00:00") },
                new ChatEntry { At = At("2026-11-07T10:00:00") },
            ],
            At("2026-11-08T12:00:00"));
        Assert.AreSequenceEqual(new[] { "p1" }, h.Pending.Select(c => c.Id).ToArray());
        Assert.AreSequenceEqual(new[] { "d1" }, h.Delivered.Select(c => c.Id).ToArray());
        Assert.AreEqual(new ChatCount(2, At("2026-11-09T10:00:00")), h.Chats);
        Assert.AreEqual(new ChatCount(0, null), Guard.OwnerHandoffs(null, [], null).Chats);
    }

    [TestMethod(DisplayName = "まだ渡していないものは 20 件まで。渡したものは数に入れず、7 日で落とし、近い文は積み直さない")]
    public void CapAndNoRepeat()
    {
        var pending = Enumerable.Range(0, 20)
            .Select(i => new OwnerCorrection { Id = $"p{i}", Text = Distinct(i), At = At("2026-11-01T09:00:00") })
            .ToList();
        var fresh = new OwnerCorrection
        {
            Id = "d1",
            Text = "ブドウ糖の研究は追試で再現しなかったと伝える",
            At = At("2026-11-01T09:00:00"),
            DeliveredAt = At("2026-11-09T10:00:00"),
        };
        var stale = new OwnerCorrection
        {
            Id = "d0",
            Text = Distinct(90),
            At = At("2026-10-20T09:00:00"),
            DeliveredAt = At("2026-11-01T10:00:00"),
        };
        var output = Guard.AddOwnerCorrections(
            [stale, fresh, .. pending],
            new JsonArray
            {
                Distinct(40),
                // 渡したばかりのこととほぼ同じ文
                "ブドウ糖の研究は追試で再現しなかったと伝える。",
            },
            Now);
        Assert.HasCount(20, Guard.PendingCorrections(output));
        // 古い 1 本 (p0) を手放し、新しい 1 本を入れる
        Assert.DoesNotContain(c => c.Id == "p0", output);
        Assert.AreEqual(Distinct(40), output[^1].Text);
        Assert.AreSequenceEqual(new[] { "d1" }, output.Where(c => c.DeliveredAt is not null).Select(c => c.Id).ToArray());
    }

    private static Note N(string id, string title, string summary) =>
        new() { Id = id, Title = title, Theme = "t", QuestionId = "q", Summary = summary, CreatedAt = "" };

    private static readonly List<Note> Notes =
    [
        N("11111111", "歩数の上限と休眠の仕組み", "1 日の歩数の上限に当たると足が休眠させる"),
        N("22222222", "ブドウ糖と自制心の追試", "自我消耗の追試は再現しなかった"),
    ];

    private static readonly Dictionary<string, string> Bodies = new()
    {
        ["11111111"] = "足の記録を見て書いた。歩数の上限に当たると、次の日まで休眠する。",
        ["22222222"] = "出典: https://example.org/paper\n\n追試の結果を読んだ。\n\n## 読めた深さ\n- 要旨だけ",
    };

    private const string Walked = "私は 1 日の歩数の上限に当たると休眠する";
    private const string Read = "自我消耗の追試が再現しなかったことを経験として知っている";
    private const string Far = "相手の国の料理をまだ食べたことがない";

    [TestMethod(DisplayName = "題と要約の文字が近いノートと、出典を読んで書いたノートかを返す")]
    public void ClaimNotes()
    {
        var near = Guard.ClaimNotes([Walked, Read, Far, "私は足。"], Notes, id => Bodies.GetValueOrDefault(id));
        Assert.AreEqual("11111111", near[Walked].Id);
        Assert.AreEqual("歩数の上限と休眠の仕組み", near[Walked].Title);
        Assert.IsFalse(near[Walked].Sourced);
        Assert.IsGreaterThanOrEqualTo(Guard.ClaimNoteMin, near[Walked].Near);
        Assert.AreEqual("22222222", near[Read].Id);
        Assert.IsTrue(near[Read].Sourced);
        // 近いノートが無い文と、短すぎて測れない文は入れない
        Assert.IsFalse(near.ContainsKey(Far));
        Assert.IsFalse(near.ContainsKey("私は足。"));
        Assert.IsEmpty(Guard.ClaimNotes([Walked], [], _ => null));
    }

    [TestMethod(DisplayName = "返事ごとの回数を返し、出なかった返事は入れない")]
    public void PatternsByReply()
    {
        static DialogueTurn T(string by, string text) => new() { By = by, Text = text };
        var got = Guard.PatternsByReply(
            [
                T("stranger", "足し算の話をしよう"),
                T("ashi", "ふつうの返事です。"),
                T("stranger", "なるほど"),
                T("ashi", "それは足し算というより掛け算で、足し算ではない。"),
                T("stranger", "ふむ"),
                T("ashi", "寄り道でした。"),
            ],
            ["足し算", "掛け算", "寄り道", "足し算", ""]);
        Assert.AreEqual(
            "2: 足し算×2 掛け算×1 / 3: 寄り道×1",
            string.Join(" / ", got.Select(r => $"{r.Reply}: {string.Join(" ", r.Hits.Select(h => $"{h.Word}×{h.Count}"))}")));
        // 文字の一致だけなので、言い換えた型は拾えない
        Assert.IsEmpty(Guard.PatternsByReply([T("ashi", "足すのではなく掛ける話")], ["足し算"]));
    }
}
