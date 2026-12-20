using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

public sealed record DeliveredResult(List<OwnerCorrection> Ledger, List<string> Delivered);

public sealed record WithdrawResult(List<OwnerCorrection> Ledger, List<OwnerCorrection> Withdrawn, List<string> Refused);

public sealed record ChatCount(int Count, string? LastAt);

public sealed record OwnerHandoffsResult(List<OwnerCorrection> Pending, List<OwnerCorrection> Delivered, ChatCount Chats);

public sealed record SelfCitedFollowup(string Id, string Title, string Line, List<NoteRef> Later);

/// <summary>束ねた訂正の 1 本。Guessed は指す返事の記録が無く、文字の近さだけでこの組に寄せたもの (TS の guessed?: true)</summary>
public sealed record GroupedCorrection(OwnerCorrection Item, bool Guessed = false);

public sealed record CorrectionGroup
{
    /// <summary>指す返事の時刻 (chat.jsonl の at)。無ければ、指す返事の記録が無いものどうし</summary>
    public string? ChatAt { get; init; }
    /// <summary>その返事のときの持ち主の言葉 (chat.jsonl に見つかったとき)</summary>
    public string? Question { get; init; }
    public required List<GroupedCorrection> Items { get; init; }
    /// <summary>本数が CORRECTIONS_PER_REPLY を超え、頭が取り下げられるものが 2 本以上ある (まとめ直せる)</summary>
    public bool Crowded { get; init; }
}

public sealed record ClaimNote(string Id, string Title, bool Sourced, double Near);

public sealed record CloseHint
{
    public required NoteRef Note { get; init; }
    public required CloseHintQuestion Question { get; init; }
    /// <summary>id: 問いの ID がノートの題・要約・本文に出ている / text: 問いの文字がノートの題・要約に出ている</summary>
    public required string By { get; init; }
    /// <summary>by が text のときの近さ</summary>
    public double? Near { get; init; }
    /// <summary>by が id のとき、ID が出てきた前後</summary>
    public string? Excerpt { get; init; }
}

public sealed record CloseHintQuestion(string Id, string Text);

public static partial class Guard
{
    /// <summary>
    /// 持ち主に渡すものを台帳に足す (ほぼ同じものは重ねない、まだ渡していないものは 20 件まで)。
    /// 渡した印の付いたものとも比べる。kind は answer (確かめて合っていた・答えが出た知らせ) のときだけ。
    /// chatAt は足が知っているとき、chats は頭が書いた reply_at を引き当てる相手
    /// </summary>
    public static List<OwnerCorrection> AddOwnerCorrections(
        List<OwnerCorrection>? prev,
        JsonNode? texts,
        DateTimeOffset now,
        string? questionId = null,
        string? kind = null,
        string? chatAt = null,
        IReadOnlyList<ChatEntry>? chats = null)
    {
        var output = new List<OwnerCorrection>(prev ?? []);
        foreach (var t in JsLike.SliceList(JsLike.ArrOrOne(texts), 0, 5))
        {
            // 文だけ (前の形) か、{ text, reply_at }
            JsonNode? text0;
            JsonNode? replyAtRaw;
            if (t is JsonObject o) (text0, replyAtRaw) = (o["text"], o["reply_at"]);
            else if (t is JsonArray) (text0, replyAtRaw) = (null, null);
            else (text0, replyAtRaw) = (t, null);
            if (JsLike.Str(text0) is not { } s || JsLike.Trim(s) == "") continue;
            var text = JsLike.Slice(JsLike.Trim(s), 0, 400);
            var at = chatAt ?? ReplyAt(replyAtRaw, chats ?? []);
            var g = Bigrams(text);
            var twin = output.FindIndex(c => Jaccard(g, Bigrams(c.Text)) >= NearDuplicate);
            if (twin >= 0)
            {
                var same = output[twin];
                // 重ねない。指す返事が分かっていなかった内省の訂正なら、欄だけ埋める (文は変えない)
                if (!string.IsNullOrEmpty(at) && string.IsNullOrEmpty(same.ChatAt) && string.IsNullOrEmpty(same.QuestionId)
                    && string.IsNullOrEmpty(same.DeliveredAt))
                    output[twin] = same with { ChatAt = at };
                continue;
            }
            output.Add(new OwnerCorrection
            {
                Id = Store.NewId(),
                Text = text,
                At = Time.Iso(now),
                QuestionId = string.IsNullOrEmpty(questionId) ? null : questionId,
                Kind = string.IsNullOrEmpty(kind) ? null : kind,
                ChatAt = string.IsNullOrEmpty(at) ? null : at,
            });
        }
        return CapCorrections(output, now);
    }

    [GeneratedRegex("(?:([0-9]{4})-)?([0-9]{1,2})-([0-9]{1,2})[ T]+([0-9]{1,2}):([0-9]{2})")]
    private static partial Regex ReplyStamp();

    /// <summary>
    /// 頭が書いた「指す返事の日時」(日本時間の形、例: 2026-10-24 21:15。年は無くてもよい) を、
    /// chat.jsonl の返事の時刻 (at) に引き当てる。分まで合う返事が無ければ null
    /// </summary>
    public static string? ReplyAt(JsonNode? raw, IReadOnlyList<ChatEntry> chats)
    {
        if (JsLike.Str(raw) is not { } s) return null;
        var m = ReplyStamp().Match(JsLike.Nfkc(s));
        if (!m.Success) return null;
        static string Two(string x) => x.PadLeft(2, '0');
        var key = $"{Two(m.Groups[2].Value)}-{Two(m.Groups[3].Value)} {Two(m.Groups[4].Value)}:{m.Groups[5].Value}";
        var year = m.Groups[1].Success ? m.Groups[1].Value : "";
        return chats
            .Select(c => c.At)
            .Where(at =>
            {
                var st = Time.LocalStamp(at);
                return JsLike.Slice(st, 5, 16) == key && (year == "" || JsLike.Slice(st, 0, 4) == year);
            })
            .Order(StringComparer.Ordinal)
            .LastOrDefault();
    }

    private const int CorrectionsMax = 20;
    /// <summary>渡した印の付いたものを残す日数 (内省が来ないときの上限)</summary>
    private const int DeliveredKeepDays = 7;

    /// <summary>まだ渡していないものは新しい 20 件、渡したものは 7 日以内の新しい 20 件に保つ (並びは変えない)</summary>
    private static List<OwnerCorrection> CapCorrections(List<OwnerCorrection> list, DateTimeOffset now)
    {
        var pending = JsLike.SliceList(list.Where(c => string.IsNullOrEmpty(c.DeliveredAt)).ToList(), -CorrectionsMax);
        var fresh = Time.Ms(now) - DeliveredKeepDays * 86400e3;
        var delivered = JsLike.SliceList(
            list.Where(c => !string.IsNullOrEmpty(c.DeliveredAt) && JsLike.DateParse(c.DeliveredAt) >= fresh).ToList(), -CorrectionsMax);
        var keep = new HashSet<OwnerCorrection>(ReferenceEqualityComparer.Instance);
        foreach (var c in pending) keep.Add(c);
        foreach (var c in delivered) keep.Add(c);
        return list.Where(keep.Contains).ToList();
    }

    /// <summary>台帳のうち、まだ持ち主に渡していないもの</summary>
    public static List<OwnerCorrection> PendingCorrections(IReadOnlyList<OwnerCorrection>? list) =>
        (list ?? []).Where(c => string.IsNullOrEmpty(c.DeliveredAt)).ToList();

    /// <summary>
    /// まだ持ち主に伝えていない訂正の数と、いちばん古いものを台帳に置いた時刻 (確かめた答えは数えない)。
    /// 話す画面に足が出す (持ち主が任せた判断、2026-11-11)
    /// </summary>
    public static (int Count, string? Oldest) UnsaidFixes(IReadOnlyList<OwnerCorrection>? list)
    {
        var fixes = PendingCorrections(list).Where(c => c.Kind != "answer").ToList();
        var oldest = fixes.Select(c => c.At).Order(StringComparer.Ordinal).FirstOrDefault();
        return (fixes.Count, string.IsNullOrEmpty(oldest) ? null : oldest);
    }

    /// <summary>
    /// 持ち主に渡したもの (頭の申告 delivered_corrections の ID) に、渡した時刻の印を付ける。
    /// by は read (持ち主が画面で読んで印を付けた) のときだけ
    /// </summary>
    public static DeliveredResult MarkDelivered(IReadOnlyList<OwnerCorrection>? prev, JsonNode? ids, DateTimeOffset now, string? by = null)
    {
        var told = JsLike.Arr(ids).Select(JsLike.Str).OfType<string>().ToHashSet();
        var delivered = new List<string>();
        var ledger = (prev ?? []).Select(c =>
        {
            if (!string.IsNullOrEmpty(c.DeliveredAt) || !told.Contains(c.Id)) return c;
            delivered.Add(c.Id);
            return c with { DeliveredAt = Time.Iso(now), DeliveredBy = string.IsNullOrEmpty(by) ? c.DeliveredBy : by };
        }).ToList();
        return new DeliveredResult(CapCorrections(ledger, now), delivered);
    }

    /// <summary>
    /// 内省が取り下げた、まだ渡していないもの (withdrawn_corrections の ID) を台帳から外す。
    /// 足が確かめた結果 (questionId の付いた訂正・答え) は外さない (持ち主が任せた判断、2026-11-11)
    /// </summary>
    public static WithdrawResult WithdrawCorrections(IReadOnlyList<OwnerCorrection>? prev, JsonNode? ids)
    {
        var asked = JsLike.Arr(ids).Select(JsLike.Str).OfType<string>().ToHashSet();
        var withdrawn = new List<OwnerCorrection>();
        var refused = new List<string>();
        var ledger = (prev ?? []).Where(c =>
        {
            if (!asked.Contains(c.Id) || !string.IsNullOrEmpty(c.DeliveredAt)) return true;
            if (!string.IsNullOrEmpty(c.QuestionId) || c.Kind == "answer")
            {
                refused.Add(c.Id);
                return true;
            }
            withdrawn.Add(c);
            return false;
        }).ToList();
        return new WithdrawResult(ledger, withdrawn, refused);
    }

    /// <summary>内省で一度見せた「渡したもの」を台帳から落とす (shown は内省に見せたときの ID)</summary>
    public static List<OwnerCorrection> DropShownDelivered(IReadOnlyList<OwnerCorrection>? prev, IEnumerable<string> shown)
    {
        var ids = shown.ToHashSet();
        return (prev ?? []).Where(c => !(!string.IsNullOrEmpty(c.DeliveredAt) && ids.Contains(c.Id))).ToList();
    }

    /// <summary>
    /// 内省に見せる、持ち主に渡すものの台帳。まだ渡していないもの・渡したもの・前回の内省 (since) の後に
    /// 持ち主との対話があったか (Ashi の改善案、2026-10-27・11-02)
    /// </summary>
    public static OwnerHandoffsResult OwnerHandoffs(IReadOnlyList<OwnerCorrection>? ledger, IReadOnlyList<ChatEntry> chats, string? since = null)
    {
        var after = chats.Select(c => c.At).Where(at => string.IsNullOrEmpty(since) || JsLike.Gt(at, since)).Order(StringComparer.Ordinal).ToList();
        return new OwnerHandoffsResult(
            PendingCorrections(ledger),
            (ledger ?? []).Where(c => !string.IsNullOrEmpty(c.DeliveredAt)).ToList(),
            new ChatCount(after.Count, after.Count > 0 ? after[^1] : null));
    }

    [GeneratedRegex("#[0-9]{2,}")]
    private static partial Regex IssueNumber();

    /// <summary>訂正の文から、後のノートを引く手がかり (issue・PR の番号と、問いやノートの ID) を拾う</summary>
    public static List<string> CorrectionKeys(string text, string? id = null, string? questionId = null)
    {
        var keys = new List<string>();
        void Add(string k)
        {
            if (!keys.Contains(k)) keys.Add(k);
        }
        foreach (Match m in IssueNumber().Matches(text)) Add(m.Value);
        foreach (Match m in JsLike.HexId().Matches(text)) Add(m.Value);
        if (!string.IsNullOrEmpty(questionId)) Add(questionId);
        if (!string.IsNullOrEmpty(id)) keys.Remove(id);
        return keys;
    }

    public static List<string> CorrectionKeys(OwnerCorrection c) => CorrectionKeys(c.Text, c.Id, c.QuestionId);

    /// <summary>訂正 1 本に添える、後のノートの本数の上限</summary>
    public const int CorrectionLaterMax = 3;

    /// <summary>
    /// まだ渡していない訂正ごとに、置いた日より後に書いたノートのうち、訂正の手がかりを題・要約・本文に
    /// 含むものを添える (f2277d78、Ashi の改善案、2026-11-19)
    /// </summary>
    public static Dictionary<string, List<NoteRef>> CorrectionFollowups(
        IReadOnlyList<OwnerCorrection> pending, IReadOnlyList<Note> notes, Func<string, string?> body)
    {
        var output = new Dictionary<string, List<NoteRef>>();
        foreach (var c in pending)
        {
            var keys = CorrectionKeys(c);
            if (keys.Count == 0) continue;
            var later = JsLike.SliceList(notes
                .Where(n => JsLike.Gt(n.CreatedAt, c.At) && n.Incomplete != true)
                .Where(n =>
                {
                    var text = $"{n.Title}\n{n.Summary}\n{body(n.Id) ?? ""}";
                    return keys.Any(k => k != n.Id && text.Contains(k, StringComparison.Ordinal));
                })
                .ToList(), -CorrectionLaterMax)
                .Select(n => new NoteRef(n.Id, n.Title))
                .ToList();
            if (later.Count > 0) output[c.Id] = later;
        }
        return output;
    }

    /// <summary>自己記述が引いているノートのうち、後のノートが触れたものを内省に並べる本数の上限</summary>
    public const int SelfCitedMax = 5;

    /// <summary>
    /// 自己記述が ID で引いているノートについて、それより後に書いたノートのうち、その ID に触れているものを、
    /// 自己記述の行と並べる (4ab10051、Ashi の改善案、2026-11-18)
    /// </summary>
    public static List<SelfCitedFollowup> SelfCitedFollowups(string self, IReadOnlyList<Note> notes, Func<string, string?> body)
    {
        var byId = MapBy(notes, n => n.Id);
        var lines = self.Split('\n');
        var output = new List<SelfCitedFollowup>();
        var seen = new HashSet<string>();
        foreach (Match m in JsLike.HexId().Matches(self))
        {
            if (!byId.TryGetValue(m.Value, out var cited) || seen.Contains(cited.Id)) continue;
            seen.Add(cited.Id);
            var later = JsLike.SliceList(notes
                .Where(n => JsLike.Gt(n.CreatedAt, cited.CreatedAt) && n.Id != cited.Id)
                .Where(n => $"{n.Title}\n{n.Summary}\n{body(n.Id) ?? ""}".Contains(cited.Id, StringComparison.Ordinal))
                .ToList(), -3)
                .Select(n => new NoteRef(n.Id, n.Title))
                .ToList();
            if (later.Count == 0) continue;
            output.Add(new SelfCitedFollowup(
                cited.Id, cited.Title, JsLike.Trim(lines.FirstOrDefault(l => l.Contains(cited.Id, StringComparison.Ordinal)) ?? ""), later));
            if (output.Count >= SelfCitedMax) break;
        }
        return output;
    }

    /// <summary>同じ返事への、まだ渡していない訂正がこの本数を超えたら、内省でまとめ直しを促す</summary>
    public const int CorrectionsPerReply = 3;

    private sealed class Group
    {
        public string? ChatAt;
        public string? Question;
        public List<GroupedCorrection> Items = [];
        public List<HashSet<string>> Grams = [];
    }

    /// <summary>
    /// まだ渡していないものを、指している持ち主への返事ごとに束ねる (内省に並べるため)。足は並べて数えるだけで、
    /// まとめ直しはしない (62a79425、Ashi の改善案、2026-11-11)
    /// </summary>
    public static List<CorrectionGroup> GroupCorrections(IReadOnlyList<OwnerCorrection> pending, IReadOnlyList<ChatEntry> chats, IReadOnlyList<Question> qs)
    {
        var born = new Dictionary<string, string>();
        foreach (var q in qs.Where(q => q.Source == "chat")) born[q.Id] = q.CreatedAt;
        var asked = new Dictionary<string, string?>();
        foreach (var c in chats) asked[c.At] = c.Question;
        var groups = new List<Group>();
        var loose = new List<OwnerCorrection>();
        foreach (var c in pending)
        {
            var chatAt = !string.IsNullOrEmpty(c.ChatAt) ? c.ChatAt
                : !string.IsNullOrEmpty(c.QuestionId) ? born.GetValueOrDefault(c.QuestionId)
                : "";
            if (string.IsNullOrEmpty(chatAt))
            {
                loose.Add(c);
                continue;
            }
            var g = groups.FirstOrDefault(x => x.ChatAt == chatAt);
            if (g is null)
            {
                var question = asked.GetValueOrDefault(chatAt);
                g = new Group { ChatAt = chatAt, Question = string.IsNullOrEmpty(question) ? null : question };
                groups.Add(g);
            }
            g.Items.Add(new GroupedCorrection(c));
            g.Grams.Add(Bigrams(c.Text));
        }
        // 指す返事の分からないものは、いちばん文字の近い組へ (同じ近さなら先にできた組)
        foreach (var c in loose)
        {
            var b = Bigrams(c.Text);
            Group? best = null;
            var bestNear = 0.0;
            foreach (var g in groups)
            {
                var near = g.Grams.Count == 0 ? double.NegativeInfinity : g.Grams.Max(x => Jaccard(b, x));
                if (near >= Similar && (best is null || near > bestNear))
                {
                    best = g;
                    bestNear = near;
                }
            }
            if (best is not null)
            {
                best.Items.Add(new GroupedCorrection(c with { }, true));
                best.Grams.Add(b);
            }
            else groups.Add(new Group { Items = [new GroupedCorrection(c)], Grams = [b] });
        }
        static string First(Group g) =>
            g.Items.Aggregate(g.Items.Count > 0 ? g.Items[0].Item.At : "", (a, c) => JsLike.Lt(c.Item.At, a) ? c.Item.At : a);
        return groups
            .OrderBy(First, StringComparer.Ordinal)
            .Select(g => new CorrectionGroup
            {
                ChatAt = string.IsNullOrEmpty(g.ChatAt) ? null : g.ChatAt,
                Question = string.IsNullOrEmpty(g.Question) ? null : g.Question,
                // 置いた順に並べ直す (寄せたものが後ろに固まらないように)
                Items = g.Items.OrderBy(x => x.Item.At, StringComparer.Ordinal).ToList(),
                Crowded = g.Items.Count > CorrectionsPerReply
                    && g.Items.Count(x => string.IsNullOrEmpty(x.Item.QuestionId) && x.Item.Kind != "answer") >= 2,
            })
            .ToList();
    }

    [GeneratedRegex(@"^[ぁ-ゟ]+\z")]
    private static partial Regex AllHiragana();

    /// <summary>文字 2 つ組のうち、ひらがなだけのもの (助詞や活用語尾) を除く</summary>
    private static HashSet<string> ContentGrams(string text) =>
        BigramList(text).Where(g => !AllHiragana().IsMatch(g)).ToHashSet(StringComparer.Ordinal);

    /// <summary>ContentGrams を入れた順に (近さを数える順に意味は無いが、TS と同じに)</summary>
    private static List<string> ContentGramList(string text) =>
        BigramList(text).Where(g => !AllHiragana().IsMatch(g)).ToList();

    /// <summary>自分について言った文の、中身の文字の組のうちこれ以上がノートの題・要約に出ていたら「近いノート」とする</summary>
    public const double ClaimNoteMin = 0.3;
    private const int ClaimGramsMin = 4;

    [GeneratedRegex("https?://|## 読めた深さ")]
    private static partial Regex Sourced();

    /// <summary>
    /// よそ者との会話で自分について言った文ごとに、題と要約の文字が一番近いノートを添える。頭は呼ばない
    /// (Ashi の改善案、2026-11-09)
    /// </summary>
    public static Dictionary<string, ClaimNote> ClaimNotes(IReadOnlyList<string> claims, IReadOnlyList<Note> notes, Func<string, string?> body)
    {
        var output = new Dictionary<string, ClaimNote>();
        if (claims.Count == 0 || notes.Count == 0) return output;
        var grams = notes.Select(n => (N: n, G: ContentGrams($"{n.Title} {n.Summary}"))).ToList();
        foreach (var claim in claims.Distinct())
        {
            var c = ContentGramList(claim);
            // 短すぎる文は、たまたまの一致で当たるので測らない
            if (c.Count < ClaimGramsMin) continue;
            Note? best = null;
            var bestNear = 0.0;
            // 同じ近さなら新しいノートを取る (notes は古い順)
            foreach (var (n, g) in grams)
            {
                var hit = c.Count(g.Contains);
                var near = (double)hit / c.Count;
                if (near >= ClaimNoteMin && (best is null || near >= bestNear))
                {
                    best = n;
                    bestNear = near;
                }
            }
            if (best is null) continue;
            output[claim] = new ClaimNote(best.Id, best.Title, Sourced().IsMatch(body(best.Id) ?? ""), JsLike.Round(bestNear * 100) / 100);
        }
        return output;
    }

    /// <summary>開いた問いの文の、中身の文字の組のうちこれ以上がノートの題・要約に出ていたら「閉じる候補」</summary>
    public const double CloseHintMin = 0.4;
    private const int CloseHintGramsMin = 6;
    /// <summary>内省に並べる閉じる候補の数 (全部で)</summary>
    public const int CloseHintsMax = 8;
    private const int CloseHintsPerNote = 3;
    /// <summary>候補を探すノートの数の上限 (前回の内省の後に書いたもののうち新しい順)</summary>
    private const int CloseHintNotes = 15;

    [GeneratedRegex(@"^[0-9a-f]{8}\z")]
    private static partial Regex WholeHexId();

    /// <summary>
    /// 前回の内省 (since) の後に書いたノートが、元の問いとは別の開いた問いに答えていそうなもの
    /// (38a38fd2、Ashi の改善案、2026-11-11)。頭は呼ばない。足は閉じない
    /// </summary>
    public static List<CloseHint> CloseHints(IReadOnlyList<Note> notes, IReadOnlyList<Question> qs, Func<string, string?> body, string? since = null)
    {
        var open = qs.Where(q => q.Status == "open").Select(q => (Q: q, G: ContentGramList(q.Text))).ToList();
        if (open.Count == 0) return [];
        var hasSince = !string.IsNullOrEmpty(since);
        var fresh = JsLike.SliceList(
            notes.Where(n => n.Incomplete != true && (!hasSince || JsLike.Gt(n.CreatedAt, since))).ToList(),
            hasSince ? -CloseHintNotes : -10);
        var best = new Dictionary<string, CloseHint>();
        // 古い順に見て、同じ強さなら新しいノートを取る
        foreach (var n in fresh)
        {
            var head = $"{n.Title} {n.Summary}";
            var full = $"{head}\n{NoteFindings(body(n.Id) ?? "")}";
            var g = ContentGrams(head);
            foreach (var (q, c) in open)
            {
                if (q.Id == n.QuestionId || string.CompareOrdinal(q.CreatedAt, n.CreatedAt) >= 0) continue;
                var at = -1;
                if (WholeHexId().IsMatch(q.Id))
                {
                    var m = Regex.Match(full, $"(?<![0-9a-f]){q.Id}(?![0-9a-f])");
                    at = m.Success ? m.Index : -1;
                }
                CloseHint? hint = null;
                if (at >= 0)
                {
                    hint = new CloseHint
                    {
                        Note = new NoteRef(n.Id, n.Title),
                        Question = new CloseHintQuestion(q.Id, q.Text),
                        By = "id",
                        Excerpt = JsLike.Trim(JsLike.Spaces().Replace(JsLike.Slice(full, Math.Max(0, at - 60), at + 100), " ")),
                    };
                }
                else if (c.Count >= CloseHintGramsMin)
                {
                    var hit = c.Count(g.Contains);
                    var near = JsLike.Round((double)hit / c.Count * 100) / 100;
                    if (near >= CloseHintMin)
                        hint = new CloseHint
                        {
                            Note = new NoteRef(n.Id, n.Title),
                            Question = new CloseHintQuestion(q.Id, q.Text),
                            By = "text",
                            Near = near,
                        };
                }
                if (hint is null) continue;
                if (!best.TryGetValue(q.Id, out var prev) || Strength(hint) >= Strength(prev)) best[q.Id] = hint;
            }
        }
        return best.Values.OrderByDescending(Strength).ToList();
    }

    /// <summary>ID が出ていれば、文字の近さより強い手がかり</summary>
    private static double Strength(CloseHint h) => h.By == "id" ? 2 : h.Near ?? 0;

    /// <summary>内省に並べる分 (ノート 1 本につき CLOSE_HINTS_PER_NOTE 本、全部で CLOSE_HINTS_MAX 本まで、強い順)</summary>
    public static List<CloseHint> ShownCloseHints(IReadOnlyList<CloseHint> hints)
    {
        var perNote = new Dictionary<string, int>();
        var output = new List<CloseHint>();
        foreach (var h in hints)
        {
            var n = perNote.GetValueOrDefault(h.Note.Id);
            if (n >= CloseHintsPerNote) continue;
            perNote[h.Note.Id] = n + 1;
            output.Add(h);
            if (output.Count >= CloseHintsMax) break;
        }
        return output;
    }
}
