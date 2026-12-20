using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;
using static Ashi.JsCompat;

namespace Ashi.Legs;

/// <summary>
/// 持ち主と話すときの言い回しの台帳とリンタ (legs/style.ts)。
///
/// 持ち主に「Claude っぽい言い回しを減らせないか」と聞かれ (2026-10-09)、Ashi が自分の癖を挙げた:
/// 冒頭で相手を持ち上げる・「言いにくいことですが」のクッション・「聞かせてください」で毎回締める・
/// 文末が「〜と思います」「〜かもしれません」に寄る・会話なのに見出しと太字で報告書の形になる。
/// プロンプトで「〜するな」と書くより確実に効くよう、足が返す前に数え、超えたら 1 回だけ書き直させる。
/// 何が「Claude っぽい」かは持ち主が決める (台帳は持ち主の指摘から育つ。足は中身を決めない)
/// </summary>
public static partial class Style
{
    /// <summary>
    /// 訳調: 英語に元の形がある (That's an important point → 大事な点です) / 口ぐせ: 日本語の中の
    /// アシスタントの振る舞い (急がなくて大丈夫)。原因で効く直し方が違う (Ashi の改善案、2026-10-10)
    /// </summary>
    private static readonly string[] Kinds = ["訳調", "口ぐせ"];

    /// <summary>最初の台帳。2026-10-09 に Ashi が自分の返事を見返して挙げた言い回し</summary>
    public static readonly IReadOnlyList<string> SeedPhrases =
    [
        "大事な",
        "筋が通って",
        "正確に言って",
        "言いにくいことですが",
        "聞かせてください",
        "急がなくて大丈夫",
        "先に断っておきます",
        "ここから先は私の推測です",
    ];

    private const int MaxPhrases = 100;

    /// <summary>台帳。無ければ最初の一覧</summary>
    public static List<PhraseEntry> PhraseLedger(Store store) =>
        store.Phrases() ?? SeedPhrases.Select(text => new PhraseEntry { Text = text, From = "seed", At = "2026-10-09T00:00:00.000Z" }).ToList();

    /// <summary>持ち主が指摘した言い回しを台帳に足す (同じものは重ねない)</summary>
    /// <param name="raw">語句だけの文字列か { text, kind } の配列 (頭の答えをそのまま)</param>
    /// <param name="from">owner / seed / edit</param>
    public static List<string> AddPhrases(Store store, JsonNode? raw, string from, DateTimeOffset now)
    {
        if (raw is not JsonArray arr) return [];
        var ledger = PhraseLedger(store);
        var known = ledger.Select(p => p.Text).ToHashSet();
        var added = new List<string>();
        foreach (var x in Slice(arr.ToList(), 0, 10))
        {
            // 語句だけでも、{ text, kind } でもよい
            var t = Str(x) ?? (x is JsonObject o ? Str(o["text"]) : null) ?? "";
            var kindValue = x is JsonObject ko ? Str(ko["kind"]) : null;
            var kind = Kinds.FirstOrDefault(k => k == kindValue);
            var text = Slice(Trim(t), 0, 40);
            if (text.Length < 2 || known.Contains(text)) continue;
            known.Add(text);
            added.Add(text);
            ledger.Add(new PhraseEntry { Text = text, From = from, At = Time.Iso(now), Kind = kind });
        }
        if (added.Count > 0) store.SavePhrases(Slice(ledger, -MaxPhrases));
        return added;
    }

    private static string? Str(JsonNode? v) =>
        v is JsonValue jv && jv.GetValueKind() == System.Text.Json.JsonValueKind.String ? jv.GetValue<string>() : null;

    /// <summary>
    /// 総称・全称・確度の語。Ashi が自分の誤り 10 件を分けたら、9 件がこれらの語で支えの範囲を越えた部分
    /// だった (「プロは」「回ごとに」「保証がある」。Ashi の改善案、2026-10-10)。精度は低くてよい。
    /// 主語が総称の文 (「〜は〜する」) は規則では拾えないので、拾うのは語だけ
    /// </summary>
    [GeneratedRegex("必ず|絶対|すべて|全て|全部|どれも|誰でも|誰もが|いつも|常に|決して|保証|例外なく|100[" + Space + "]*%|100%|みんな|普遍|どんな[^。]{0,8}も")]
    public static partial Regex Sweeping();

    /// <summary>外に出す発言から、総称・全称・確度の語を含む文を拾う (1 回 8 文まで)</summary>
    public static List<string> SweepingSentences(IEnumerable<string> texts)
    {
        var output = new List<string>();
        foreach (var t in texts)
            foreach (var s in Sentences(t))
                if (Sweeping().IsMatch(s) && !output.Contains(s)) output.Add(Slice(s, 0, 200));
        return Slice(output, 0, 8);
    }

    /// <summary>持ち込みを見る文字の並びの長さ</summary>
    public const int CarryN = 8;

    /// <summary>漢字かカタカナ</summary>
    [GeneratedRegex("[一-鿿゠-ヿ]")]
    private static partial Regex Strong();

    [GeneratedRegex("[" + Space + "。、!?!?「」()()]")]
    private static partial Regex CarryBreak();

    public sealed record Carried(int Reply, string Phrase, string From);

    /// <summary>
    /// 返事に、前の文章 (自己記述・直前のよそ者との会話の自分の返事) と同じ文字の並び (CarryN 字、漢字か
    /// カタカナを 2 字以上含むもの) が出たら拾う。最初の返事の型の言葉しか数えておらず、二つ目以降の返事や、
    /// 前の会話の言い回しの持ち込みに気づけなかった (Ashi の改善案、2026-10-12)。1 つの返事と出どころの組で 1 つ、
    /// 全部で 10 まで
    /// </summary>
    public static List<Carried> CarriedPhrases(IReadOnlyList<string> replies, IReadOnlyList<(string Label, string Text)> sources)
    {
        static bool IsStrong(string g) => Strong().Count(g) >= 2 && !CarryBreak().IsMatch(g);
        var grams = sources.Select(s =>
        {
            var set = new HashSet<string>();
            for (var i = 0; i + CarryN <= s.Text.Length; i++)
            {
                var g = s.Text.Substring(i, CarryN);
                if (IsStrong(g)) set.Add(g);
            }
            return (s.Label, Set: set);
        }).ToList();
        var output = new List<Carried>();
        for (var i = 0; i < replies.Count; i++)
        {
            var r = replies[i];
            foreach (var g in grams)
            {
                for (var k = 0; k + CarryN <= r.Length; k++)
                {
                    var piece = r.Substring(k, CarryN);
                    if (!g.Set.Contains(piece)) continue;
                    output.Add(new Carried(i + 1, piece, g.Label));
                    break;
                }
            }
        }
        return Slice(output, 0, 10);
    }

    /// <summary>文の冒頭として比べる字数</summary>
    public const int OpeningN = 15;
    /// <summary>冒頭と自己記述の行が、漢字・カタカナを含む 2 字の組でこの割合以上重なったら拾う</summary>
    public const double NearOpening = 0.5;

    [GeneratedRegex("[" + Space + @"。、,.!?!?「」『』()()・\-*]")]
    private static partial Regex BigramStrip();

    /// <summary>漢字かカタカナを含む 2 字の組 (ひらがなだけの組は、言い回しの手がかりにならないので数えない)</summary>
    private static HashSet<string> StrongBigrams(string t)
    {
        var s = BigramStrip().Replace(t, "");
        var output = new HashSet<string>();
        for (var i = 0; i + 2 <= s.Length; i++)
        {
            var g = s.Substring(i, 2);
            if (Strong().IsMatch(g)) output.Add(g);
        }
        return output;
    }

    [GeneratedRegex("^[" + Space + @"\-*・#0-9.)]+")]
    private static partial Regex LineLead();

    [GeneratedRegex("(?<=[。!?!?])")]
    private static partial Regex AfterStop();

    public sealed record NearOpeningHit(int Reply, string Sentence, string Line, bool Lead);

    /// <summary>
    /// 返事の文の冒頭 (OpeningN 字) が、自己記述の行と文字の組で近いものを拾う。CarriedPhrases は
    /// CarryN 字の完全一致だけで、言い回しを変えて冒頭に貼り付いた規則の文 (「二択のまま答える」と
    /// 「二択で答えるなら」) を拾えなかった (0d80a74d、Ashi の改善案、2026-11-13)。近さは、漢字・カタカナを
    /// 含む 2 字の組の重なり (少ない側で割る) が NearOpening 以上で、重なりが 2 組以上。返事の最初の文なら
    /// Lead を付ける。足は近さを測るだけで、型の持ち込みかどうかは頭が読み分ける。閾値は作った例で決めた
    /// もので、本番の精度は分からない。1 つの返事と自己記述の行の組で 1 つ、全部で 10 まで
    /// </summary>
    public static List<NearOpeningHit> NearOpenings(IReadOnlyList<string> replies, string self)
    {
        // 行を文に割って比べる (行ごとだと、長い行の他の文の組で割られて近さが薄まった)
        var lines = self.Split('\n')
            .Select(l => Trim(LineLead().Replace(l, "", 1)))
            .SelectMany(l => AfterStop().Split(l).Select(Trim))
            .Where(l => l.Length >= 6)
            .Select(l => (L: l, G: StrongBigrams(Slice(l, 0, 40))))
            .Where(x => x.G.Count >= 2)
            .ToList();
        var output = new List<NearOpeningHit>();
        for (var i = 0; i < replies.Count; i++)
        {
            var seen = new HashSet<string>();
            var ss = Sentences(replies[i]);
            for (var k = 0; k < ss.Count; k++)
            {
                var s = ss[k];
                var g = StrongBigrams(Slice(s, 0, OpeningN));
                if (g.Count < 2) continue;
                foreach (var x in lines)
                {
                    if (seen.Contains(x.L)) continue;
                    var shared = g.Count(b => x.G.Contains(b));
                    if (shared >= 2 && (double)shared / Math.Min(g.Count, x.G.Count) >= NearOpening)
                    {
                        seen.Add(x.L);
                        output.Add(new NearOpeningHit(i + 1, Slice(s, 0, 60), Slice(x.L, 0, 60), k == 0));
                    }
                }
            }
        }
        return Slice(output, 0, 10);
    }

    [GeneratedRegex(@"(?<=[。!?!?])|\n")]
    private static partial Regex SentenceBreak();

    [GeneratedRegex(@"^[-*・0-9.)(]+\z")]
    private static partial Regex OnlyMarks();

    /// <summary>文に分ける (句点・感嘆・問い・改行)</summary>
    private static List<string> Sentences(string t) =>
        SentenceBreak().Split(t).Select(Trim).Where(x => x.Length > 0 && !OnlyMarks().IsMatch(x)).ToList();

    [GeneratedRegex(@"(?:と思います|かもしれません|でしょう|気がします)[。!?!?]*\z")]
    private static partial Regex Hedge();

    [GeneratedRegex("(?:[??]|ください[。!]?)[" + Space + @"]*\z")]
    private static partial Regex Asks();

    [GeneratedRegex("^#{1,6}[" + Space + "]", RegexOptions.Multiline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"\*\*[^*]+\*\*")]
    private static partial Regex Bold();

    [GeneratedRegex("[((]推測[))]")]
    private static partial Regex Guess();

    [GeneratedRegex("[、,]")]
    private static partial Regex Comma();

    [GeneratedRegex(@"\n[" + Space + @"]*\n")]
    private static partial Regex ParagraphBreak();

    [GeneratedRegex(@"\b[0-9a-f]{8}\b", RegexOptions.ECMAScript)]
    private static partial Regex NoteId();

    /// <summary>文末がぼかしの文がこの割合以上なら書き直す (5 文以上のとき)</summary>
    public const double HedgeShare = 0.4;
    /// <summary>質問で終わる返事がこの回数続いたら書き直す (今回を含む)</summary>
    public const int AskStreak = 3;

    /// <summary>
    /// 返事を数える。当たったものを、書き直すときに頭に見せる文で返す。空なら直さない。
    /// previous は直前までの返事 (古い順)
    /// </summary>
    public static List<string> LintReply(string reply, IReadOnlyList<string> phrases, IReadOnlyList<string> previous)
    {
        var output = new List<string>();
        var ss = Sentences(reply);
        // 「」の中は、言い回しそのものを話題にしている引用なので数えない (Ashi が癖を説明した返事まで
        // 書き直しに回していた。2026-10-10)
        var plain = Unquote(reply);
        var first = Unquote(ss.Count > 0 ? ss[0] : "");
        var opening = phrases.Where(p => first.Contains(p, StringComparison.Ordinal)).ToList();
        if (opening.Count > 0)
            output.Add($"冒頭の文で、持ち主が Claude っぽいと言った言い回しを使っている({string.Concat(opening.Select(p => $"「{p}」"))})");
        var uses = phrases.Select(p => (p, n: CountSplit(plain, p))).Where(x => x.n > 0).ToList();
        var total = uses.Sum(x => x.n);
        if (total > 2)
            output.Add($"持ち主が Claude っぽいと言った言い回しを {Num(total)} 回使っている({string.Join("・", uses.Select(x => $"「{x.p}」{Num(x.n)}"))})");
        var hedged = ss.Count(x => Hedge().IsMatch(x));
        if (ss.Count >= 5 && (double)hedged / ss.Count >= HedgeShare)
            output.Add($"文末が「〜と思います」「〜かもしれません」の文が {Num(hedged)} / {Num(ss.Count)}。推測は文の中に「(推測)」と付け、文末は言い切る");
        static bool IsAsk(string t) => Asks().IsMatch(Trim(t));
        var streak = Slice(previous, -(AskStreak - 1)).Append(reply).ToList();
        if (streak.Count >= AskStreak && streak.All(IsAsk))
            output.Add($"質問や「〜ください」で終わる返事が {Num(AskStreak)} 回続いている。今回は質問で締めない");
        if (Heading().IsMatch(reply)) output.Add("見出しを使っている(会話は平文)");
        var bold = Bold().Count(reply);
        if (bold > 1) output.Add($"太字が {Num(bold)} か所(1 か所まで)");
        // 訳調の印。相手を「あなた」と呼ぶ (you)、主語の「私は」(I)、抽象名詞で受ける言い方。持ち主の見立て
        // (違和感は英語の訳から来ている) と Ashi の改善案から (2026-10-10)
        var t = Translationese(plain);
        if (t.Anata >= AnataMax)
            output.Add($"相手を「あなた」と {Num(t.Anata)} 回呼んでいる。日本語の会話では呼ばずに済ませる");
        if (t.Watashi >= WatashiMax)
            output.Add($"主語の「私は」が {Num(t.Watashi)} 回。日本語では省ける");
        if (t.Katachi >= KatachiMax)
            output.Add($"「〜という形です」「〜という線です」で受ける文が {Num(t.Katachi)}。中身を直接言う");
        return output;
    }

    /// <summary>訳調の印の数</summary>
    public const int AnataMax = 3;
    public const int WatashiMax = 2;
    public const int KatachiMax = 2;

    [GeneratedRegex("あなた")]
    private static partial Regex Anata();

    [GeneratedRegex("(?:私|わたし)は")]
    private static partial Regex Watashi();

    [GeneratedRegex("という(?:形|線)(?:です|だ|になります)")]
    private static partial Regex Katachi();

    public sealed record TranslationeseCount(int Anata, int Watashi, int Katachi);

    public static TranslationeseCount Translationese(string t) =>
        new(Anata().Count(t), Watashi().Count(t), Katachi().Count(t));

    [GeneratedRegex("「[^」]*」")]
    private static partial Regex Quoted();

    /// <summary>「」の中を空にする</summary>
    private static string Unquote(string t) => Quoted().Replace(t, "「」");

    /// <summary>返事 1 通の癖の数 (前後を比べる物差し)</summary>
    public sealed record StyleCount
    {
        public double Phrases { get; init; }
        public double HedgeShare { get; init; }
        public bool Asks { get; init; }
        public double Headings { get; init; }
        public double Bold { get; init; }
        public double Guess { get; init; }
        public double Anata { get; init; }
        public double Watashi { get; init; }
        /// <summary>
        /// 文の長さ・段落の長さの変動係数 (標準偏差 ÷ 平均) と、読点の率 (1 文字あたり)。人と LLM の日本語で
        /// 実際に差が出たのは、名指しの言い回しより、長さのばらつきの小ささと読点の多さだった
        /// (Ashi のノート 2a8edb39 と改善案、2026-10-12)
        /// </summary>
        public double SentenceCv { get; init; }
        public double ParagraphCv { get; init; }
        public double CommaRate { get; init; }

        /// <summary>keyof StyleCount の順で、数にした値 (asks は 1 / 0)</summary>
        public IEnumerable<(string Key, double Value)> Values()
        {
            yield return ("phrases", Phrases);
            yield return ("hedgeShare", HedgeShare);
            yield return ("asks", Asks ? 1 : 0);
            yield return ("headings", Headings);
            yield return ("bold", Bold);
            yield return ("guess", Guess);
            yield return ("anata", Anata);
            yield return ("watashi", Watashi);
            yield return ("sentenceCv", SentenceCv);
            yield return ("paragraphCv", ParagraphCv);
            yield return ("commaRate", CommaRate);
        }
    }

    /// <summary>変動係数。2 つ未満なら 0</summary>
    private static double Cv(IReadOnlyList<double> xs)
    {
        if (xs.Count < 2) return 0;
        var m = xs.Aggregate(0.0, (a, x) => a + x) / xs.Count;
        if (m == 0 || double.IsNaN(m)) return 0;
        var v = xs.Aggregate(0.0, (a, x) => a + (x - m) * (x - m)) / xs.Count;
        return Math.Sqrt(v) / m;
    }

    public static StyleCount CountStyle(string reply, IReadOnlyList<string> phrases)
    {
        var plain = Unquote(reply);
        var ss = Sentences(reply);
        var t = Translationese(plain);
        return new StyleCount
        {
            Phrases = phrases.Aggregate(0, (a, p) => a + CountSplit(plain, p)),
            HedgeShare = ss.Count > 0 ? (double)ss.Count(x => Hedge().IsMatch(x)) / ss.Count : 0,
            Asks = Asks().IsMatch(Trim(reply)),
            Headings = Heading().Count(reply),
            Bold = Bold().Count(reply),
            Guess = Guess().Count(reply),
            Anata = t.Anata,
            Watashi = t.Watashi,
            SentenceCv = Cv(ss.Select(x => (double)x.Length).ToList()),
            ParagraphCv = Cv(ParagraphBreak().Split(reply).Select(x => (double)Trim(x).Length).Where(n => n > 0).ToList()),
            CommaRate = reply.Length > 0 ? (double)Comma().Count(reply) / reply.Length : 0,
        };
    }

    public sealed record OpeningAndClosing(string At, string First, string Last);

    /// <summary>
    /// 返事の冒頭の文と締めの文 (新しい順)。台帳の語句を禁じても、同じ働きの別の言い方 (「筋が通って」→
    /// 「理にかなって」) にすり抜けうるが、機械では見分けられない (Ashi の改善案、2026-10-10)。
    /// 持ち上げ・クッション・締めの質問が出るのは冒頭と締めなので、そこだけ並べて持ち主が目で見て台帳に足す
    /// </summary>
    /// <param name="chats">at と reply を見る</param>
    public static List<OpeningAndClosing> OpeningsAndClosings(IEnumerable<ChatEntry> chats, int n = 20) =>
        chats
            .Where(c => string.CompareOrdinal(c.At, StyleSince) >= 0)
            .OrderByDescending(c => c.At, StringComparer.Ordinal)
            .Take(n)
            .Select(c =>
            {
                var ss = Sentences(c.Reply);
                return new OpeningAndClosing(
                    c.At,
                    Slice(ss.Count > 0 ? ss[0] : "", 0, 160),
                    ss.Count > 1 ? Slice(ss[^1], 0, 160) : "");
            })
            .ToList();

    /// <summary>話し方を直した日。これより前と後で返事の癖を比べる</summary>
    public const string StyleSince = "2026-10-10T00:00:00.000Z";

    public sealed record StyleGroup(string Label, int N, Dictionary<string, double> Avg, int Rewritten, int LostInRewrite);

    /// <summary>返事を前と後に分け、1 通あたりの平均を出す</summary>
    /// <param name="chats">at・reply・draft・rewritten を見る</param>
    /// <param name="owner">持ち主の文章 (渡された材料・ブログ)。基準線として同じ値を並べる</param>
    public static List<StyleGroup> StyleComparison(IReadOnlyList<ChatEntry> chats, IReadOnlyList<string> phrases, IReadOnlyList<string>? owner = null)
    {
        owner ??= [];
        var groups = new List<(string Label, List<ChatEntry> Xs)>
        {
            ("直す前", chats.Where(c => string.CompareOrdinal(c.At, StyleSince) < 0).ToList()),
            ("直した後", chats.Where(c => string.CompareOrdinal(c.At, StyleSince) >= 0).ToList()),
        };
        if (owner.Count > 0)
            groups.Add(("持ち主の文章", owner.Select(reply => new ChatEntry { At = "", Reply = reply, Rewritten = false }).ToList()));
        // 書き直しで (推測) の印やノートの ID が減ったもの (中身を変えるなと言っている)
        static int Marks(string t) => Guess().Count(t) + NoteId().Count(t);
        return groups.Select(g =>
        {
            var counts = g.Xs.Select(c => CountStyle(c.Reply, phrases)).ToList();
            var avg = new Dictionary<string, double>();
            foreach (var (k, _) in new StyleCount().Values())
                avg[k] = counts.Count > 0
                    ? counts.Aggregate(0.0, (a, c) => a + c.Values().First(v => v.Key == k).Value) / counts.Count
                    : 0;
            var lost = g.Xs.Count(c => c.Rewritten == true && !string.IsNullOrEmpty(c.Draft) && Marks(c.Reply) < Marks(c.Draft));
            return new StyleGroup(g.Label, g.Xs.Count, avg, g.Xs.Count(c => c.Rewritten == true), lost);
        }).ToList();
    }
}
