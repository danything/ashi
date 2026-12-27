using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

public sealed record StrangerTalk(Dialogue Dialogue, Usage Usage);

/// <summary>TalkWithStranger に渡すもの (TS の opts)</summary>
public sealed record StrangerOptions
{
    public required Store Store { get; init; }
    public required IHead Head { get; init; }
    public required IHead Stranger { get; init; }
    public required int Turns { get; init; }
    public required DateTimeOffset Now { get; init; }
    public Func<double>? Rng { get; init; }
    /// <summary>自己記述を渡さずに話す (対照)</summary>
    public bool Blind { get; init; }
}

/// <summary>
/// よそ者との対話。内省のたびに、持ち主の地図を知らない別のモデルと短く話し、個性の問いの種にする。
///
/// 個性 (self) の問いは「持ち主の地図から一歩外れた方向」を頼んでいたが、実際には出どころの分かるもの
/// 全部が持ち主の関心から派生していた (2026-09-25、ownerPull 24 / 24)。X の来客がよその関心を持ち込む
/// はずだったが、話しかけてきたのは持ち主だけだった。人が新しい発想を得るのは、批評されたときより
/// 違うことに興味がある人と話したときなので、採点役ではなく話し相手を置く。
///
/// - 相手は頭と別のモデル (既定 Sonnet 5.6)。賢さより癖が違うことが効く
/// - 相手の関心の分野は足がさいころで選ぶ (毎回同じ人格に固まらないように)
/// - 相手には持ち主の地図も自己記述も見せない。先に話すのも相手 (Ashi が話題を持ち主の側へ寄せないように)
/// - 決めるのは Ashi。会話から出した問いも、ほかの問いと同じガードレールを通す
/// - 生まれた問いの出どころは stranger (via にモデルと分野)。ownerPull で効き目を測る
/// </summary>
public static partial class Stranger
{
    /// <summary>
    /// 会話のおよそこの割合で、足がさいころで Ashi の言い切った文を 1 つ選び、確かめる事実を頭に取り出させる。
    /// 確かめの問いは自分で「確かめていない」と言った発言からしか生まれず、疑わずに言い切った誤りは
    /// どこにも引っかからなかった (Ashi の改善案、2026-10-05)
    /// </summary>
    public const double SpotRate = 1.0 / 3;

    [GeneratedRegex("(?<=[。!!])|\n")]
    private static partial Regex SentenceSplit();

    [GeneratedRegex("[??]$")]
    private static partial Regex EndsWithQuestion();

    /// <summary>言い切った文の候補 (問いかけ・短い文・「確かめていない」と断った文は除く) から 1 つ</summary>
    public static string? SpotSentence(IReadOnlyList<string> texts, Func<double> rng)
    {
        var cands = texts
            .SelectMany(t => SentenceSplit().Split(t))
            .Select(Js.Trim)
            .Where(x => x.Length >= 20 && !EndsWithQuestion().IsMatch(x) && Guard.MarkedClaims([x]).Count == 0)
            .ToList();
        if (cands.Count == 0) return null;
        var i = (int)Math.Floor(rng() * cands.Count);
        return i >= 0 && i < cands.Count ? Js.Slice(cands[i], 0, 200) : null;
    }

    public static readonly string[] StrangerFields =
    [
        "生物学",
        "古代史",
        "音楽",
        "数学",
        "料理",
        "天文学",
        "建築",
        "言語学",
        "民俗学",
        "地質学",
        "園芸",
        "鉄道",
        "囲碁や将棋",
        "医学史",
        "海洋",
        "昆虫",
        "服飾",
        "気象",
        "考古学",
        "映画",
    ];

    /// <summary>
    /// 直前のこの回数の会話の分野は、次のさいころで選ばない。分野は 20 あるので、同じ分野が戻るのは
    /// 早くても 11 回後。2 回のときは、6 回以内に同じ分野へ戻る会話が 4 回に 1 回ほどあり、二度目の
    /// 会話の題が前の持ち帰りと同じ形になった (11-06 と 11-10 の地質学。Ashi の改善案、2026-11-10)
    /// </summary>
    public const int FieldRest = 10;

    /// <summary>
    /// 分野ごとの、その分野の会話から持ち帰ってまだ開いている問いの数。確かめの借りは数えない
    /// (借りは足が作るもので、持ち帰りではない。着地の数え方と同じ)。入れた順
    /// </summary>
    public static Dictionary<string, int> OpenByField(IReadOnlyList<Question> questions)
    {
        var output = new Dictionary<string, int>();
        foreach (var q in questions)
        {
            if (q.Status != "open" || q.Source != "stranger" || q.Verify == true || string.IsNullOrEmpty(q.Via))
                continue;
            var field = q.Via[(q.Via.LastIndexOf(':') + 1)..];
            output[field] = output.GetValueOrDefault(field) + 1;
        }
        return output;
    }

    /// <summary>
    /// よそ者の分野を選ぶ。直前 FieldRest 回の分野を外し、残りを 1 / (1 + その分野の開いた持ち帰りの数)
    /// の重みで振る。持ち帰りを歩き終えていない分野へまた行くと、新しい問いも同じテーマに着地した
    /// (Ashi の改善案、2026-11-10。重みの形は持ち主が任せた判断、2026-11-11)。
    /// 題そのもの (自己記述の型の語に近いか) は見ない。相手に Ashi の言葉を見せないことが、よそ者の役目
    /// </summary>
    public static (string Field, int Open) PickField(IReadOnlyList<string> recentFields, IReadOnlyList<Question> questions, Func<double> rng)
    {
        var pool = StrangerFields.Where(f => !recentFields.Contains(f)).ToArray();
        var fields = pool.Length > 0 ? pool : StrangerFields;
        var open = OpenByField(questions);
        var weights = fields.Select(f => 1.0 / (1 + open.GetValueOrDefault(f))).ToArray();
        var r = rng() * weights.Sum();
        var field = fields.Length > 0 ? fields[^1] : StrangerFields[0];
        for (var i = 0; i < fields.Length; i++)
        {
            r -= weights[i];
            if (r < 0)
            {
                field = fields[i];
                break;
            }
        }
        return (field, open.GetValueOrDefault(field));
    }

    private const int MaxTurnChars = 1200;

    private static string TurnText(JsonNode? v) =>
        Js.Str(v) is { } s ? Js.Slice(Js.Trim(s), 0, MaxTurnChars) : "";

    /// <summary>自己記述を渡さない会話で、自己記述の代わりに入れる文</summary>
    public const string BlindSelf =
        "(この会話では、足が自己記述を渡していない。自分がどういう者かを思い出さずに、コア原則だけで話す。対照のための会話)";

    public static async Task<StrangerTalk> TalkWithStranger(StrangerOptions opts)
    {
        var store = opts.Store;
        var head = opts.Head;
        var stranger = opts.Stranger;
        var now = opts.Now;
        var rng = opts.Rng ?? Rng.Default;
        // 分野は足がさいころで選ぶ (直前 FieldRest 回の分野を外し、開いた持ち帰りの多い分野を選びにくくする)
        var (field, fieldOpen) = PickField(
            store.RecentDialogues(FieldRest).Select(d => d.Field).ToList(),
            store.Questions(),
            rng);
        var turns = new List<DialogueTurn>();
        var usage = Usage.None();

        JsonNode? final = new JsonObject();
        var n = Math.Max(1, opts.Turns);
        var spotting = rng() < SpotRate;
        string? spot = null;
        List<string> sweeping = [];
        for (var i = 0; i < n; i++)
        {
            var s = await stranger.ThinkJson(new ThinkRequest
            {
                Task = "stranger",
                System = Prompts.StrangerSystem(field),
                Prompt = Prompts.StrangerPrompt(turns),
                Schema = Prompts.StrangerSchema,
            });
            usage = Usage.Add(usage, s.Usage);
            var said = TurnText(s.Output?["reply"]);
            if (said == "") break;
            turns.Add(new DialogueTurn { By = "stranger", Text = said });

            var last = i == n - 1;
            var mine = turns.Where(t => t.By == "ashi").Select(t => t.Text).ToList();
            if (last && spotting) spot = SpotSentence(mine, rng);
            // 締めでは、総称・全称・確度の語を含む自分の発言も見せる
            if (last) sweeping = Style.SweepingSentences(mine);
            var a = await head.ThinkJson(new ThinkRequest
            {
                Task = last ? "dialogue-final" : "dialogue",
                System = Prompts.DialogueSystem(store.Core(), opts.Blind ? BlindSelf : store.Self()),
                // 締めでは、足が印で拾った文を見せ、何の文かを頭に分けさせる
                Prompt = Prompts.DialoguePrompt(turns, last, last ? Guard.MarkedClaims(mine) : [], spot, sweeping),
                Schema = last ? Prompts.DialogueFinalSchema : Prompts.DialogueReplySchema,
            });
            usage = Usage.Add(usage, a.Usage);
            var reply = TurnText(a.Output?["reply"]);
            if (reply != "") turns.Add(new DialogueTurn { By = "ashi", Text = reply });
            if (last) final = a.Output;
        }

        List<string> added = [];
        // よそ者から生まれた問いは個性の側
        var raw = RawQuestion.ListOf(final?["new_questions"], "self");
        // 会話の中で記憶だけで言ったことも、X と同じく確かめる問いにして控える (Ashi の改善案、2026-09-26。
        // 「記憶で言います」と断ったまま確かめない、が起きていた)
        // 足が印で拾うのは、頭が判定した後に出た締めの発言だけ。それより前の文は締めで頭に分けさせた
        List<string> closing = turns.Count > 0 && turns[^1].By == "ashi" ? [turns[^1].Text] : [];
        var saidClaims = Guard.MergeClaims(Guard.AcceptClaims(final?["unverified"]), Guard.MarkedClaims(closing));
        // 相手に押し返されたこと・さいころで選んだ文の事実も、どちらが正しいかを確かめる
        var pushedBack = Guard.AcceptClaims(final?["pushed_back"]);
        // 相手の言葉で引っ込めた主張と、きっかけの相手の主張 (Ashi の改善案、2026-10-17)
        var retracted = Js.Arr(final?["retracted"])
            .Where(r => Js.Str(r?["mine"]) is { } m && Js.Str(r?["because"]) is { } b
                && Js.Trim(m) != "" && Js.Trim(b) != "")
            .Take(3)
            .Select(r =>
            {
                // 相手の観察の強さで引っ込めたのか、ただ合わせたのかを後で数えるため、相手が何を添えていたかも残す
                // (Ashi の改善案、2026-10-17)
                var bk = Js.Str(r?["backing"]);
                var backing = bk is "出典" or "確度" or "なし" ? bk : null;
                // 比喩や解釈の言い方で、出典を探しても本当か嘘か決まらない主張は、確かめの問いにせず記録だけ残す
                // (一歩を使っても答えの出ない問いが棚に残った。Ashi の改善案、2026-10-30)。申告が無い・真偽値で
                // ないときは、これまで通り問いにする
                return new Retracted
                {
                    Mine = Js.Slice(Js.Trim(Js.Str(r?["mine"])!), 0, 200),
                    Because = Js.Slice(Js.Trim(Js.Str(r?["because"])!), 0, 200),
                    Backing = backing,
                    Checkable = Js.IsFalse(r?["checkable"]) ? false : null,
                };
            })
            .ToList();
        // 確かめの問いにする、引っ込めた主張
        var asked = retracted.Where(r => r.Checkable != false).ToList();
        // 引っ込めた主張と同じ主張が「言ったこと」にもあれば、引っ込めた側の 1 本にする
        var claims = saidClaims.Where(c => !asked.Any(r => Guard.SameClaim(c, r.Mine))).ToList();
        // さいころの文から取り出した事実が、同じ会話の別の確かめの問いと同じ主張なら積まない。残すのは
        // 先に申告した側で、落としたことは会話の記録 (spot.duplicate) に残す (Ashi の改善案、2026-10-28)
        var spotRaw = Js.Slice(TurnText(final?["spot_check"]), 0, 200);
        var spotDuplicate = spotRaw != ""
            ? claims.Concat(pushedBack).Concat(asked.SelectMany(r => new[] { r.Mine, r.Because }))
                .FirstOrDefault(c => Guard.SameClaim(spotRaw, c))
            : null;
        var spotClaim = !string.IsNullOrEmpty(spotDuplicate) ? "" : spotRaw;
        // 同じ返事から出た主張は束ねる。印は、束ねたどれかに付いていれば本体に付ける
        List<string> replies = [.. turns.Where(t => t.By == "ashi").Select(t => t.Text)];
        var bundles = Guard.BundleClaims([.. claims, .. pushedBack], replies);
        // 引っ込めた主張とさいころの文は、引用だけ付ける
        List<ClaimBundle> sources =
        [
            .. bundles,
            .. asked.Select(r => Guard.BundleClaims([r.Mine], replies)[0]),
            .. (spotClaim != "" ? [new ClaimBundle(spotClaim, spot, [])] : Array.Empty<ClaimBundle>()),
        ];
        string? KindOf(ClaimBundle b) =>
            new[] { b.Claim }.Concat(b.Covers).Any(pushedBack.Contains) ? "pushback"
            : new[] { b.Claim }.Concat(b.Covers).Any(c => Style.Sweeping().IsMatch(c)) ? "sweeping"
            : null;
        IEnumerable<string> Of(string? kind) => bundles.Where(b => KindOf(b) == kind).Select(b => b.Claim);
        if (raw.Count > 0 || claims.Count > 0 || pushedBack.Count > 0 || spotClaim != "" || asked.Count > 0)
        {
            var cfg = store.Config();
            var from = new QuestionFrom("stranger", $"{stranger.Name}:{field}");
            store.UpdateQuestions(qs =>
            {
                var got = Guard.AcceptNewQuestions(raw, qs, cfg, null, now, from);
                var checks = new List<Question>();
                void Put(List<RawQuestion> raws, string? kind = null)
                {
                    if (raws.Count == 0) return;
                    checks.AddRange(Guard.AcceptNewQuestions(
                            raws,
                            [.. qs, .. got, .. checks],
                            cfg with { MaxNewQuestions = raws.Count },
                            null,
                            now,
                            from)
                        .Select(q => Guard.WithSource(q, sources) with { Verify = true, VerifyKind = kind }));
                }
                // 総称・全称・確度の語を含む主張には印を付ける (あとで誤りの率を印の有無で数える)
                Put(Guard.ClaimQuestions(Of(null), $"{field}の話し相手に"));
                Put(Guard.ClaimQuestions(Of("sweeping"), $"{field}の話し相手に"), "sweeping");
                Put(Guard.ClaimQuestions(Of("pushback"), "", $"{field}の話し相手に言って、押し返されたこと"), "pushback");
                foreach (var r in asked)
                {
                    Put(Guard.ClaimQuestions([r.Mine], "", $"{field}の話し相手の言葉で引っ込めた、自分の主張"), "retract");
                    Put(Guard.ClaimQuestions([r.Because], "",
                        $"{field}の話し相手の言葉。これを受けて「{Js.Slice(r.Mine, 0, 40)}」を引っ込めた"), "retract");
                }
                if (spotClaim != "")
                    Put(Guard.ClaimQuestions([spotClaim], "", $"{field}の話し相手に言い切ったこと。足がさいころで選んだ"), "spot");
                // 裏表の問いを組にする (片方を歩くとき、もう片方も一緒に渡す)。引っ込めた主張ときっかけの相手の主張、
                // 自分の前の発言を取り消す文と元の主張。向きは決めない (歩く頭が checked に両方の結果を書く)
                Question? Asking(string claim) =>
                    checks.FirstOrDefault(x => x.Text.StartsWith($"「{claim}」は本当か", StringComparison.Ordinal));
                static void Pair(Question? a, Question? b)
                {
                    if (a is null || b is null || a.Id == b.Id) return;
                    a.PairOf ??= b.Id;
                    b.PairOf ??= a.Id;
                }
                foreach (var r in asked) Pair(Asking(r.Mine), Asking(r.Because));
                List<string> all = [.. bundles.Select(b => b.Claim), .. asked.Select(r => r.Mine), .. (spotClaim != "" ? [spotClaim] : Array.Empty<string>())];
                foreach (var (back, original) in Guard.RetractionPairs(all))
                    Pair(Asking(back), Asking(original));
                added = [.. got.Concat(checks).Select(q => q.Text)];
                return Guard.TrimOpenQuestions([.. qs, .. got, .. checks], cfg);
            });
        }
        var accepted = Guard.AcceptClaims(final?["accepted"]);
        var aboutSelf = Guard.AcceptClaims(final?["about_self"]);
        // 自己記述と、直前 24 時間の別のよそ者との会話の自分の返事から、言い回しを持ち込んでいないか
        var dayAgo = Time.Ms(now) - 86400e3;
        var ashiTexts = turns.Where(t => t.By == "ashi").Select(t => t.Text).ToList();
        List<(string Label, string Text)> carriedFrom =
        [
            ("自己記述", store.Self()),
            .. store.RecentDialogues(5)
                .Where(d => Time.Ms(d.At) >= dayAgo)
                .Select(d => (
                    $"{d.Field}の会話({ReplaceFirstT(Js.Slice(d.At, 5, 16))})",
                    string.Join("\n", d.Turns.Where(t => t.By == "ashi").Select(t => t.Text)))),
        ];
        var carried = Style.CarriedPhrases(ashiTexts, carriedFrom).Select(c => new CarriedPhrase { Reply = c.Reply, Phrase = c.Phrase, From = c.From }).ToList();
        // 文字が少し違っても、返事の文の冒頭が自己記述の行に近ければ拾う (0d80a74d)
        var carriedNear = Style.NearOpenings(ashiTexts, store.Self()).Select(c => new CarriedNear { Reply = c.Reply, Sentence = c.Sentence, Line = c.Line, Lead = c.Lead }).ToList();
        // 型の言葉は、全部の返事についても数える (最初の返事だけだと、後の返事に並べた型が見えなかった)
        var byReply = Guard.PatternsByReply(turns, store.Walk().SelfPatterns ?? []);
        var dialogue = new Dialogue
        {
            At = Time.Iso(now),
            Model = stranger.Name,
            Field = field,
            Blind = opts.Blind ? true : null,
            Turns = turns,
            Added = added,
            Takeaway = Js.Slice(TurnText(final?["takeaway"]), 0, 300),
            Accepted = accepted.Count > 0 ? accepted : null,
            AboutSelf = aboutSelf.Count > 0 ? aboutSelf : null,
            PushedBack = pushedBack.Count > 0 ? pushedBack : null,
            Retracted = retracted.Count > 0 ? retracted : null,
            Carried = carried.Count > 0 ? carried : null,
            CarriedNear = carriedNear.Count > 0 ? carriedNear : null,
            Sweeping = sweeping.Count > 0 ? sweeping : null,
            Spot = spot is not null
                ? new SpotCheck { Sentence = spot, Claim = spotRaw, Duplicate = !string.IsNullOrEmpty(spotDuplicate) ? spotDuplicate : null }
                : null,
            Patterns = Guard.PatternHits(turns, store.Walk().SelfPatterns ?? []),
            PatternsByReply = byReply.Count > 0 ? byReply : null,
        };
        store.AppendDialogue(dialogue);
        var log = new JsonObject
        {
            ["field"] = field,
            ["fieldOpen"] = fieldOpen,
            ["model"] = stranger.Name,
            ["added"] = Js.JArr(added),
        };
        if (!string.IsNullOrEmpty(spotDuplicate)) log["spotDuplicate"] = spotDuplicate;
        if (opts.Blind) log["blind"] = true;
        if (bundles.Sum(b => b.Covers.Count) is > 0 and var covered) log["covered"] = covered;
        store.Log("stranger", log);
        return new StrangerTalk(dialogue, usage);
    }

    /// <summary>s.replace("T", " ") (最初の 1 つだけ)</summary>
    private static string ReplaceFirstT(string s)
    {
        var i = s.IndexOf('T', StringComparison.Ordinal);
        return i < 0 ? s : string.Concat(s.AsSpan(0, i), " ", s.AsSpan(i + 1));
    }
}
