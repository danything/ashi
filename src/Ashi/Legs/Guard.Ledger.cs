using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>ノートの ID と題 (頭に見せる、答えのノート・後のノート)</summary>
public sealed record NoteRef(string Id, string Title);

/// <summary>問いとノートの組 (close_by_note の当てたもの・断ったもの)</summary>
public sealed record QuestionNote(string Id, string Note);

public sealed record CloseByNoteResult(List<Question> Questions, List<QuestionNote> Closed, List<QuestionNote> Refused);

public sealed record DebtLedgerResult(List<Question> Open, List<Question> Closed, Dictionary<string, NoteRef> Notes);

public sealed record Reestimate(string Id, List<double> From, List<double> To, string Why);

public sealed record ReestimateResult(List<Question> Questions, List<Reestimate> Changed);

/// <summary>次の一歩に書いたのに歩かれなかった問いと、その理由</summary>
public sealed record MissedPromise(string Id, string Why);

/// <summary>前回の内省からの 1 歩 (walkTrail の steps)</summary>
public sealed record TrailStep
{
    public string? QuestionId { get; init; }
    public string Question { get; init; } = "";
    public string Theme { get; init; } = "";
    /// <summary>note / none / parked</summary>
    public string Result { get; init; } = "note";
    public bool Promised { get; init; }
    public string? Track { get; init; }
    public string? Reason { get; init; }
    public List<string>? Resting { get; init; }
}

public sealed record WalkTrailResult(List<TrailStep> Steps, List<string> Promised, List<string> Kept, int Unmatched);

/// <summary>持ち主に言ったことと、そのあとのノート (adviceFollowups)</summary>
public sealed record AdviceFollowup
{
    public required string At { get; init; }
    public required string Question { get; init; }
    public required string Reply { get; init; }
    public required List<NoteRef> Later { get; init; }
    /// <summary>前回の内省の後の返事 (テーマが合わなくても並べたもの)。TS の recent?: true</summary>
    public bool? Recent { get; init; }
}

public static partial class Guard
{
    /// <summary>
    /// 内省の close_by_note を当てる。開いた問いを、答えの出たノートで閉じる (answeredBy にノートの ID)。
    /// 1 回 10 件まで。束ね直しただけのノート (incomplete) は答えにせず、refused に返す
    /// </summary>
    public static CloseByNoteResult CloseByNote(IReadOnlyList<Question> qs, JsonNode? raw, IReadOnlyList<Note> notes, DateTimeOffset now)
    {
        var known = notes.Where(n => n.Incomplete != true).Select(n => n.Id).ToHashSet();
        var unfinished = notes.Where(n => n.Incomplete == true).Select(n => n.Id).ToHashSet();
        var want = new Dictionary<string, string>();
        var refused = new List<QuestionNote>();
        foreach (var x in Js.SliceList(Js.Arr(raw), 0, 10))
        {
            var q = Js.Str(Js.Get(x, "question_id")) is { } qs0 ? Js.Trim(qs0) : "";
            var n = Js.Str(Js.Get(x, "note_id")) is { } ns0 ? Js.Trim(ns0) : "";
            if (q != "" && known.Contains(n)) want[q] = n;
            else if (q != "" && unfinished.Contains(n)) refused.Add(new QuestionNote(q, n));
        }
        var closed = new List<QuestionNote>();
        var questions = qs.Select(q =>
        {
            if (!want.TryGetValue(q.Id, out var note) || q.Status != "open") return q;
            closed.Add(new QuestionNote(q.Id, note));
            return q with { Promised = null, Status = "answered", AnsweredBy = note, LastVisitedAt = Time.Iso(now) };
        }).ToList();
        return new CloseByNoteResult(questions, closed, refused);
    }

    /// <summary>
    /// 外に残っている借り (確かめの問い) の台帳。開いているものと、最近閉じたもの (Ashi の改善案、2026-10-10)
    /// </summary>
    public static DebtLedgerResult DebtLedger(IReadOnlyList<Question> qs, DateTimeOffset now, int days = 14, IReadOnlyList<Note>? notes = null)
    {
        var since = Time.Ms(now) - days * 86400e3;
        var debts = qs.Where(q => q.Verify == true).ToList();
        return new DebtLedgerResult(
            debts.Where(q => q.Status == "open").OrderBy(q => q.CreatedAt, StringComparer.Ordinal).Take(30).ToList(),
            debts
                .Where(q => q.Status != "open" && Js.DateParse(q.LastVisitedAt ?? q.CreatedAt) >= since)
                .OrderByDescending(q => q.LastVisitedAt ?? q.CreatedAt, StringComparer.Ordinal)
                .Take(15)
                .ToList(),
            // 閉じた借りの答えのノート (Ashi の改善案、2026-10-15)
            LatestNoteByQuestion(notes ?? []));
    }

    /// <summary>問いごとの、いちばん新しいノート。束ね直しただけのノート (incomplete) は外す</summary>
    public static Dictionary<string, NoteRef> LatestNoteByQuestion(IReadOnlyList<Note> notes)
    {
        var output = new Dictionary<string, NoteRef>();
        foreach (var n in notes.OrderBy(n => n.CreatedAt, StringComparer.Ordinal))
        {
            if (n.Incomplete == true) continue;
            output[n.QuestionId] = new NoteRef(n.Id, n.Title);
        }
        return output;
    }

    /// <summary>確かめの問いと文字の近い、開いている問い (確かめの問いではないもの、近い順に n 本まで)</summary>
    public static List<Question> RelatedOpen(Question q, IReadOnlyList<Question> qs, int n = 2)
    {
        if (q.Verify != true) return [];
        var g = Bigrams(q.Text);
        return qs
            .Where(x => x.Id != q.Id && x.Status == "open" && x.Verify != true)
            .Select(x => (X: x, Sim: Jaccard(g, Bigrams(x.Text))))
            .Where(r => r.Sim >= Similar)
            .OrderByDescending(r => r.Sim)
            .Take(n)
            .Select(r => r.X)
            .ToList();
    }

    /// <summary>内省の walk_together。開いている問いだけの 2〜4 本の組を、5 組まで</summary>
    public static List<List<string>> AcceptGroups(JsonNode? raw, IReadOnlyList<Question> qs)
    {
        var open = qs.Where(q => q.Status == "open").Select(q => q.Id).ToHashSet();
        var output = new List<List<string>>();
        foreach (var g in Js.Arr(raw))
        {
            var given = Js.Arr(Js.Get(g, "ids"));
            var ids = given.Select(Js.Str).OfType<string>().Where(open.Contains).Distinct().Take(4).ToList();
            if (ids.Count >= 2) output.Add(ids);
            if (output.Count >= 5) break;
        }
        return output;
    }

    /// <summary>この問いと組になっている、開いている問い (walkGroups と pairOf の両方の向き)</summary>
    public static List<Question> GroupMates(Question q, IReadOnlyList<List<string>>? groups, IReadOnlyList<Question> qs)
    {
        var ids = (groups ?? []).Where(g => g.Contains(q.Id)).SelectMany(g => g).ToHashSet();
        if (!string.IsNullOrEmpty(q.PairOf)) ids.Add(q.PairOf);
        foreach (var x in qs)
            if (x.PairOf == q.Id) ids.Add(x.Id);
        ids.Remove(q.Id);
        return qs.Where(x => ids.Contains(x.Id) && x.Status == "open").ToList();
    }

    /// <summary>内省の reestimate を当てる (開いた問いだけ、1 回 5 本まで、0〜1 に丸める)</summary>
    public static ReestimateResult ApplyReestimates(IReadOnlyList<Question> qs, JsonNode? raw)
    {
        var want = new Dictionary<string, (double I, double M, double F, string Why)>();
        foreach (var x in Js.SliceList(Js.Arr(raw), 0, 5))
        {
            if (Js.Str(Js.Get(x, "question_id")) is not { } id) continue;
            static double? N(JsonNode? v) => Js.FiniteNum(v) is { } d ? Math.Min(1, Math.Max(0, d)) : null;
            var (i, m, f) = (N(Js.Get(x, "interest")), N(Js.Get(x, "importance")), N(Js.Get(x, "feasibility")));
            if (i is null || m is null || f is null) continue;
            want[id] = (i.Value, m.Value, f.Value, Js.Slice(Js.String(Js.Get(x, "why")), 0, 300));
        }
        var changed = new List<Reestimate>();
        var questions = qs.Select(q =>
        {
            if (!want.TryGetValue(q.Id, out var w) || q.Status != "open") return q;
            changed.Add(new Reestimate(q.Id, [q.Interest, q.Importance, q.Feasibility], [w.I, w.M, w.F], w.Why));
            return q with { Interest = w.I, Importance = w.M, Feasibility = w.F, Reestimated = (q.Reestimated ?? 0) + 1 };
        }).ToList();
        return new ReestimateResult(questions, changed);
    }

    /// <summary>点数の低さで上限から手放されただけの問い (統合されたものではない)</summary>
    public static bool Reopenable(Question q) => q.Status == "dropped" && string.IsNullOrEmpty(q.MergedInto);

    /// <summary>内省の次の一歩に書かれた問いに、続けて書かれた回数を付ける。書かれなくなったら消す</summary>
    public static List<Question> MarkPromised(IReadOnlyList<Question> qs, IEnumerable<string> intentions)
    {
        var ids = intentions.SelectMany(QuestionIds).ToHashSet();
        return qs.Select(q =>
        {
            // 点数の低さで上限から手放されていた問いは、次の一歩に書かれたら開き直す (Ashi の改善案、2026-10-05)
            if (ids.Contains(q.Id) && Reopenable(q)) return q with { Status = "open", Promised = 1 };
            if (ids.Contains(q.Id)) return q with { Promised = (q.Promised ?? 0) + 1 };
            // 道具の不調で待っている約束は、書き直されなくても取っておく
            if (q.Promised is > 0 && q.RetryAfter is null) return q with { Promised = null };
            return q;
        }).ToList();
    }

    /// <summary>点数の内訳を 1 行で (select.ts の score と同じ式)</summary>
    public static string ScoreBreakdown(Question q)
    {
        var @base = 0.4 * q.Interest + 0.35 * q.Importance + 0.25 * q.Feasibility;
        // 確かめきれなかった歩み (misses) は、歩いた回数の減点に数えない
        var walked = Select.WalkedCount(q);
        var missed = q.Visits - walked;
        string[] parts =
        [
            $"見立て {Js.Fixed(@base, 2)}(面白さ {Js.Number(q.Interest)}・大事さ {Js.Number(q.Importance)}・歩けそうか {Js.Number(q.Feasibility)}。問いを作ったときの値で、あとからは変わらない)",
            q.Visits == 0
                ? "まだ歩いていない +0.15"
                : walked == 0
                    ? $"歩いた {q.Visits} 回はどれも確かめきれなかったので、歩いていない扱い +0.15"
                    : missed > 0
                        ? $"歩いた {q.Visits} 回のうち確かめきれなかった {missed} 回を除いて {walked} 回 −{Js.Fixed(0.12 * walked, 2)}"
                        : $"歩いた {q.Visits} 回 −{Js.Fixed(0.12 * q.Visits, 2)}",
        ];
        return $"{Js.Fixed(Select.Score(q), 2)} = {string.Join("、", parts)}";
    }

    /// <summary>
    /// 次の一歩に書いたのに歩かれなかった問いが、なぜ歩かれなかったか。推測でなく状態から言う
    /// (Ashi の改善案、2026-09-26)
    /// </summary>
    public static List<MissedPromise> MissedPromises(
        IReadOnlyList<string> ids,
        IReadOnlyList<Question> qs,
        IReadOnlyList<string> resting,
        /* 前回の内省からの足どり (walkTrail の steps) */
        IReadOnlyList<TrailStep>? steps = null,
        /* 前回の内省の後のノートで、この問いに答えていそうなもの (closeHints) */
        IReadOnlyList<CloseHint>? hints = null)
    {
        steps ??= [];
        var byId = MapBy(qs, q => q.Id);
        var hinted = MapBy(hints ?? [], h => h.Question.Id);
        return ids.Select(id =>
        {
            if (!byId.TryGetValue(id, out var q)) return new MissedPromise(id, "一覧に無い(ID の書き違いか、リセット前の問い)");
            if (q.Status == "answered") return new MissedPromise(id, "答えが出て閉じた");
            if (q.Status == "parked") return new MissedPromise(id, "見つからないまま未測定の棚に移った");
            if (q.Status == "dropped")
                return new MissedPromise(id, !string.IsNullOrEmpty(q.MergedInto)
                    ? $"内省で統合された → [{q.MergedInto}]"
                    : q.PremiseNote is { } broken ? $"前提が変わって手放した({broken})"
                    : "開いた問いの上限で、点数が低いものとして手放された");
            var same = qs.Where(x => x.Status == "open" && x.Track == q.Track).OrderBy(x => x, Select.RankComparer).ToList();
            var rank = same.FindIndex(x => x.Id == id) + 1;
            var top = same.Count > 0 ? same[0] : null;
            var reasons = new List<string>
            {
                $"{(q.Track == "owner" ? "先回り" : "個性")}の系統の中で点数 {rank} 位 / {same.Count} 本",
                // 何が点数を下げているかが分からなかった (Ashi の改善案、2026-10-06)
                $"点数 {ScoreBreakdown(q)}{(top is not null && top.Id != q.Id ? $"。1 位は {Js.Fixed(Select.Score(top), 2)}" : "")}",
                $"次の一歩に続けて書かれた回数 {q.Promised ?? 0}(2 回で先に歩く)",
            };
            if (q.RetryAfter is { } retry) reasons.Add($"道具の不調で空振りしたので、{Time.LocalStamp(retry)} まで待って先に歩く");
            if (q.Watch is { } w) reasons.Add($"観測中({w.Seen.Count} / {w.Times} 回)");
            if (resting.Contains(q.Theme)) reasons.Add($"テーマ「{q.Theme}」を休ませていた");
            // 代わりに何が選ばれ、何が決め手だったか (Ashi の改善案、2026-10-13・10-16)
            reasons.Add(ChoiceStory(q, steps));
            // 別の問いを歩いたノートで答えが出ているかもしれない
            var hint = hinted.TryGetValue(id, out var h)
                ? $"。ただし、別の問いを歩いたノート [{h.Note.Id}]「{Js.Slice(h.Note.Title, 0, 60)}」が閉じる候補({(h.By == "id" ? "ノートにこの問いの ID が出ている" : "足が文字の近さだけで拾った")}。答えが出ていれば close_by_note で閉じられる)"
                : "";
            return new MissedPromise(id, $"開いたまま選ばれなかった({string.Join("、", reasons)}){hint}");
        }).ToList();
    }

    private static readonly Dictionary<string, string> ReasonLabel = new()
    {
        ["score"] = "点数の順",
        ["detour"] = "さいころの寄り道",
        ["echo"] = "言い換えが続いた問いの先回し",
        ["verify"] = "確かめの先回し",
        ["observed"] = "観測の終わり",
        ["promised"] = "次の一歩に 2 回書かれた問いの先回し",
    };

    /// <summary>前回の内省からの歩みのうち、この問いの系統で何が選ばれたか</summary>
    private static string ChoiceStory(Question q, IReadOnlyList<TrailStep> steps)
    {
        var label = q.Track == "owner" ? "先回り" : "個性";
        if (steps.Count == 0) return "その間の歩みの記録が無い";
        var known = steps.Where(s => !string.IsNullOrEmpty(s.Track)).ToList();
        if (known.Count == 0) return $"その間 {steps.Count} 歩(系統の記録が無い歩みで、決め手は分からない)";
        var same = known.Where(s => s.Track == q.Track).ToList();
        if (same.Count == 0) return $"その間 {steps.Count} 歩はどれも、系統のさいころで{label}が出なかった";
        var picked = string.Join(" / ", same.Select(s =>
            $"[{s.QuestionId ?? "?"}] {(ReasonLabel.TryGetValue(s.Reason ?? "", out var l) ? l : s.Reason ?? "理由の記録なし")}"));
        var rested = same.Count(s => s.Resting?.Contains(q.Theme) == true);
        return $"その間に{label}の系統は {same.Count} 歩で、選ばれたのは {picked}{(rested != 0 ? $"。そのうち {rested} 歩はテーマ「{q.Theme}」を休ませていた" : "")}";
    }

    /// <summary>前回の内省の後の持ち主への返事を、全文で内省に並べる本数の上限</summary>
    public const int RecentRepliesMax = 3;

    /// <summary>
    /// 持ち主に言ったことと、そのあと同じテーマで書いたノート (Ashi の改善案、2026-10-06)。
    /// since (前回の内省の時刻) より後の返事は、拠ったノートが無くても全部並べる (9820c811、2026-11-11)
    /// </summary>
    public static List<AdviceFollowup> AdviceFollowups(IReadOnlyList<ChatEntry> chats, IReadOnlyList<Note> notes, int limit = 2, string? since = null)
    {
        var byId = MapBy(notes, n => n.Id);
        var output = new List<AdviceFollowup>();
        var sorted = chats.OrderByDescending(c => c.At, StringComparer.Ordinal).ToList();
        var recent = !string.IsNullOrEmpty(since)
            ? sorted.Where(c => Js.Gt(c.At, since)).Take(RecentRepliesMax).ToList()
            : [];
        List<NoteRef> LaterOf(ChatEntry c, HashSet<string> themes) =>
            Js.SliceList(notes
                .Where(n => Js.Gt(n.CreatedAt, c.At)
                    && (themes.Count == 0 || themes.Contains(n.Theme))
                    && !(c.Notes ?? []).Contains(n.Id))
                .ToList(), -5)
            .Select(n => new NoteRef(n.Id, n.Title))
            .ToList();
        HashSet<string> ThemesOf(ChatEntry c) =>
            (c.Notes ?? []).SelectMany(id => byId.TryGetValue(id, out var n) ? [n.Theme] : Array.Empty<string>()).ToHashSet();
        foreach (var c in recent)
            output.Add(new AdviceFollowup { At = c.At, Question = c.Question, Reply = c.Reply, Later = LaterOf(c, ThemesOf(c)), Recent = true });
        var older = 0;
        foreach (var c in sorted)
        {
            if (older >= limit) break;
            if (recent.Contains(c)) continue;
            var themes = ThemesOf(c);
            if (themes.Count == 0) continue;
            var later = LaterOf(c, themes);
            if (later.Count > 0)
            {
                output.Add(new AdviceFollowup { At = c.At, Question = c.Question, Reply = c.Reply, Later = later });
                older++;
            }
        }
        return output;
    }

    /// <summary>
    /// 前回の内省からの足どり。次の一歩 (intentions) に書いた問い ID と照らす (Ashi の改善案、2026-09-26)。
    /// log は新しい順
    /// </summary>
    public static WalkTrailResult WalkTrail(IReadOnlyList<LogEntry> log, IReadOnlyList<string> intentions)
    {
        var since = new List<LogEntry>();
        foreach (var e in log)
        {
            if (e.Event is "reflected" or "reset") break;
            since.Add(e);
        }
        var promised = intentions.SelectMany(QuestionIds).Distinct().ToList();
        var walkedEvents = since.Where(e => e.Event == "walked").ToList();
        walkedEvents.Reverse();
        var steps = walkedEvents.Select(e =>
        {
            var questionId = Js.Str(e["questionId"]);
            return new TrailStep
            {
                QuestionId = questionId,
                Question = Js.String(e["question"]),
                Theme = Js.String(e["theme"]),
                Result = Js.Truthy(e["parked"]) ? "parked" : Js.Str(e["found"]) == "none" ? "none" : "note",
                Promised = !string.IsNullOrEmpty(questionId) && promised.Contains(questionId),
                Track = Js.Str(e["track"]),
                Reason = Js.Str(e["reason"]),
                Resting = e["resting"] is JsonArray r ? r.Select(x => Js.Str(x) ?? Js.String(x)).ToList() : null,
            };
        }).ToList();
        var walked = steps.Select(s => s.QuestionId).Where(x => !string.IsNullOrEmpty(x)).ToHashSet();
        return new WalkTrailResult(
            steps,
            promised,
            promised.Where(walked.Contains).ToList(),
            intentions.Count(i => QuestionIds(i).Count == 0));
    }

    /// <summary>親をたどって、持ち主から生まれたか (owner / other / unknown)</summary>
    private static string Lineage(Question q, Dictionary<string, Question> byId, HashSet<string> handles)
    {
        var visited = new HashSet<string>();
        Question? cur = q;
        while (cur is not null && !visited.Contains(cur.Id))
        {
            visited.Add(cur.Id);
            if (!ReferenceEquals(cur, q) && cur.Track == "owner") return "owner";
            var parent = !string.IsNullOrEmpty(cur.ParentId) && byId.TryGetValue(cur.ParentId, out var p) ? p : null;
            if (parent is null) break;
            cur = parent;
        }
        // 根 (親をたどり切った問い) の出どころ
        var root = cur ?? q;
        if (!string.IsNullOrEmpty(root.ParentId) && byId.ContainsKey(root.ParentId)) return "unknown"; // 循環
        if (root.Source is "profile" or "chat") return "owner";
        if (root.Source == "x")
        {
            var viaOwner = root.Via?.Split(',').Any(v => handles.Contains(Js.Lower(Js.Trim(v)))) ?? false;
            return viaOwner ? "owner" : "other";
        }
        // よそ者 (別のモデル) との対話から生まれたもの。持ち主の関心の外から来た
        if (root.Source == "stranger") return "other";
        // 問い探し・出どころの記録が無い・歩いて生まれたのに親が残っていない
        return "unknown";
    }
}
