using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>選んだ結果。問いを歩く (<see cref="Choice"/>) か、問いを探させる (<see cref="SeedNeeded"/>)</summary>
public abstract record Selection;

public sealed record Choice : Selection
{
    public required Question Question { get; init; }
    /// <summary>さいころで決めた系統 (owner / self)</summary>
    public required string Track { get; init; }
    /// <summary>score: 点数の順 / detour: 寄り道 / echo: 言い換えが繰り返し出た問いを一度歩く / verify / observed: 観測が終わった / promised</summary>
    public required string Reason { get; init; }
    public required double Score { get; init; }
}

/// <summary>さいころで決めた系統に歩ける問いが無い。その系統の問いを頭に探させる</summary>
public sealed record SeedNeeded : Selection
{
    public required string Seed { get; init; }
    /// <summary>いま休ませているテーマ (探させる問いから外す)</summary>
    public required List<string> Avoid { get; init; }
}

/// <summary>
/// 行き先 (次に歩く問い) を選ぶ。頭の見立てを点数にするのも、寄り道のさいころを振るのも足。
/// 頭には選ばせない (選ばせると、いちばん面白そうな所をぐるぐる回り続ける)。(select.ts)
/// </summary>
public static partial class Select
{
    /// <summary>
    /// 点数に数える、歩いた回数。確かめきれなかった歩み (misses) は引く (Ashi の改善案、2026-11-07)
    /// </summary>
    public static int WalkedCount(Question q) => Math.Max(0, q.Visits - (q.Misses ?? 0));

    /// <summary>見立てと、何度歩いたかから出す点数</summary>
    public static double Score(Question q)
    {
        var @base = 0.4 * q.Interest + 0.35 * q.Importance + 0.25 * q.Feasibility;
        // まだ歩いていない問いは少し前へ、何度も歩いた問いは後ろへ
        var walked = WalkedCount(q);
        var novelty = walked == 0 ? 0.15 : 0;
        var fatigue = 0.12 * walked;
        return @base + novelty - fatigue;
    }

    /// <summary>
    /// よそ者との会話から出た確かめの問いを歩くとき、同じ話し相手の分野 (via) から出た、開いている確かめの
    /// 問いを、batch - 1 本まで (古い順)。X の約束 (origin) は束ねない
    /// </summary>
    public static List<Question> VerifySiblings(Question q, IReadOnlyList<Question> qs, int batch)
    {
        if (q.Verify != true || q.Source != "stranger" || string.IsNullOrEmpty(q.Via) || q.Origin is not null) return [];
        return qs
            .Where(x => x.Id != q.Id && x.Status == "open" && x.Verify == true && x.Origin is null
                && x.Source == "stranger" && x.Via == q.Via)
            .OrderBy(x => x.CreatedAt, StringComparer.Ordinal)
            .Take(Math.Max(0, batch - 1))
            .ToList();
    }

    /// <summary>頭の checked の result が、足の知っている値か</summary>
    public static bool IsVerifyResult(JsonNode? v) =>
        Js.Str(v) is "holds" or "secondary" or "overstated" or "wrong" or "unreadable";

    /// <summary>頭の checked のうち、束ねて渡した問いの結果だけ</summary>
    public static Dictionary<string, string> BatchResults(JsonNode? raw, IReadOnlyList<Question> siblings)
    {
        var ids = siblings.Select(x => x.Id).ToHashSet();
        var output = new Dictionary<string, string>();
        if (raw is not JsonArray arr) return output;
        foreach (var c in arr)
        {
            if (Js.Str(Js.Get(c, "id")) is { } id && ids.Contains(id) && IsVerifyResult(Js.Get(c, "result")))
                output[id] = Js.Str(Js.Get(c, "result"))!;
        }
        return output;
    }

    /// <summary>checked の note (外れた語句など) は、この字数で足が切る</summary>
    public const int VerifyNoteMax = 200;

    /// <summary>頭の checked に添えられた一行 (note) を、問いの ID ごとに。空は入れない</summary>
    public static Dictionary<string, string> CheckedNotes(JsonNode? raw)
    {
        var output = new Dictionary<string, string>();
        if (raw is not JsonArray arr) return output;
        foreach (var c in arr)
        {
            if (Js.Str(Js.Get(c, "id")) is not { } id || Js.Str(Js.Get(c, "note")) is not { } n) continue;
            var note = Js.Slice(Js.Trim(Js.Spaces().Replace(n, " ")), 0, VerifyNoteMax);
            if (note != "") output[id] = note;
        }
        return output;
    }

    /// <summary>
    /// 点数の順。0.01 刻みで同じなら、内省の次の一歩に書かれた問いを先に並べる (Ashi の改善案、2026-10-11)
    /// </summary>
    public static int ByRank(Question a, Question b)
    {
        var sa = Score(a);
        var sb = Score(b);
        var d = Js.Round(sb * 100) - Js.Round(sa * 100);
        if (d != 0) return Math.Sign(d);
        var p = (b.Promised is > 0 ? 1 : 0) - (a.Promised is > 0 ? 1 : 0);
        if (p != 0) return p;
        return Math.Sign(sb - sa);
    }

    /// <summary>ByRank を LINQ の OrderBy (安定) で使う形</summary>
    public static readonly IComparer<Question> RankComparer = Comparer<Question>.Create(ByRank);

    /// <summary>直近で同じテーマが何歩続いたか</summary>
    public static (string? Theme, int Count) ThemeStreak(IReadOnlyList<string> recentThemes)
    {
        if (recentThemes.Count == 0) return (null, 0);
        var theme = recentThemes[0];
        var count = 0;
        foreach (var t in recentThemes)
        {
            if (t != theme) break;
            count++;
        }
        return (theme, count);
    }

    /// <summary>この回数だけ言い換えが出て、まだ歩いていない問いは先に歩く</summary>
    public const int EchoLimit = 3;

    /// <summary>外で確かめずに言ったことを確かめる問いは、この日数歩かれなければ先に歩く</summary>
    public const int VerifyAfterDays = 2;

    /// <summary>確かめの問いのテーマ (X・よそ者・持ち主に確かめずに言ったこと)</summary>
    public const string VerifyTheme = "確かめること";

    /// <summary>直近 themeWindow 歩のうち、確かめの問いをこの数まで先に回す</summary>
    public const int VerifyWindowMax = 3;

    /// <summary>2 回書かれた問いの系統がこの歩数続けてさいころで出なければ、1 歩だけ譲る</summary>
    public const int PromiseWait = 3;

    /// <summary>問いを探しただけの歩みの印。テーマとしては数えない</summary>
    public const string Seeding = "(問いを探す)";

    /// <summary>
    /// いま休ませるテーマ。連続 (themeStreakLimit) と、直近 themeWindow 歩のうち themeWindowMax 回
    /// </summary>
    public static List<string> RestingThemes(IReadOnlyList<string> recentThemes, Config cfg)
    {
        var output = new List<string>();
        void Add(string t)
        {
            if (!output.Contains(t)) output.Add(t);
        }
        var walked = recentThemes.Where(t => t != Seeding).ToList();
        var streak = ThemeStreak(walked);
        if (streak.Theme is not null && streak.Count >= cfg.ThemeStreakLimit) Add(streak.Theme);
        var counts = new Dictionary<string, int>();
        foreach (var t in walked.Take(cfg.ThemeWindow)) counts[t] = counts.GetValueOrDefault(t) + 1;
        foreach (var (t, n) in counts)
            if (n >= cfg.ThemeWindowMax) Add(t);
        return output;
    }

    public static Selection SelectQuestion(
        IReadOnlyList<Question> questions,
        IReadOnlyList<string> recentThemes,
        Config cfg,
        Func<double>? rng = null,
        DateTimeOffset? now = null,
        /* 直近の歩みの系統 (新しい順、問い探しも含む) */
        IReadOnlyList<string>? recentTracks = null)
    {
        rng ??= Rng.Default;
        var at = now ?? Time.Now();
        recentTracks ??= [];
        var avoid = RestingThemes(recentThemes, cfg);
        // 先に系統を決める。その系統が空でも、もう一方には回さない (2026-09-25)
        var dice = rng() < cfg.OwnerShare ? "owner" : "self";
        var other = dice == "owner" ? "self" : "owner";
        // 観測の途中と、道具が戻るのを待っている問いは選ばない
        bool Held(Question q) => Observations.Waiting(q, cfg) || Stalls.Waiting(q, at);
        Question? PromisedIn(string t) =>
            questions
                .Where(q => q.Status == "open" && q.Track == t && (q.Promised ?? 0) >= 2 && !Held(q))
                .OrderByDescending(q => q.Promised ?? 0)
                .FirstOrDefault();
        // 次の一歩に 2 回書いた問いがもう一方の系統にあり、その系統が PROMISE_WAIT 歩続けて出ていなければ、
        // さいころを 1 歩だけ譲る (Ashi の改善案、2026-10-17)
        var waited = recentTracks.Count >= PromiseWait && recentTracks.Take(PromiseWait).All(t => t != other);
        var handover = PromisedIn(dice) is null && waited ? PromisedIn(other) : null;
        if (handover is not null)
            return new Choice { Question = handover, Score = Score(handover), Track = other, Reason = "promised" };
        var track = dice;
        var candidates = questions
            .Where(q => q.Status == "open" && !avoid.Contains(q.Theme) && q.Track == track && !Held(q))
            .Select(q => (Question: q, Score: Score(q)))
            .OrderBy(c => c.Question, RankComparer)
            .ToList();
        var top = candidates.Count > 0 ? candidates[0] : default;
        var rest = candidates.Skip(1).ToList();
        // 外で確かめずに言ったことは、VERIFY_AFTER_DAYS 日歩かれなければ先に確かめる (Ashi の改善案、2026-09-26)
        var verifiedLately = recentThemes.Where(t => t != Seeding).Take(cfg.ThemeWindow).Count(t => t == VerifyTheme);
        // 持ち主との対話で記憶で言ったことは、日を置かず、確かめの枠の上限も越えて先に確かめる (2026-10-22)
        bool Owner(Question q) => q.Origin is null && q.Verify == true && q.Source == "chat";
        var overdue = questions
            .Where(q => q.Status == "open"
                && (q.Track == track || Owner(q))
                && (q.Verify == true || q.Origin is not null)
                && q.Visits == 0
                && (Owner(q)
                    || (verifiedLately < VerifyWindowMax
                        && Time.Ms(at) - Js.DateParse(q.CreatedAt) >= VerifyAfterDays * 86400e3)))
            // 枠が限られるので、相手が返事を待っている X の約束と持ち主への借りを先に
            .OrderBy(q => q.Origin is null ? 1 : 0)
            .ThenBy(q => Owner(q) ? 0 : 1)
            .ThenBy(q => q.CreatedAt, StringComparer.Ordinal)
            .FirstOrDefault();
        if (overdue is not null)
            return new Choice { Question = overdue, Score = Score(overdue), Track = overdue.Track, Reason = "verify" };
        // 観測が終わった問いは、結果を渡して歩く
        if (questions.FirstOrDefault(q => q.Status == "open" && q.Track == track && Observations.Ripe(q)) is { } ripe)
            return new Choice { Question = ripe, Score = Score(ripe), Track = track, Reason = "observed" };
        // 内省の次の一歩に 2 回続けて書かれた問いは、1 回必ず歩く (Ashi の改善案、2026-09-26)
        var promised = PromisedIn(track);
        if (promised is not null)
            return new Choice { Question = promised, Score = Score(promised), Track = track, Reason = "promised" };
        // 歩ける問いが無いかは、先に回すもの (確かめ・約束) を見た後で決める (持ち主が任せた判断、2026-11-11)
        if (candidates.Count == 0) return new SeedNeeded { Seed = track, Avoid = avoid };
        // 言い換えが ECHO_LIMIT 回以上出たのに、まだ 1 度も歩いていない問いは、1 回だけ先に歩く
        var echo = candidates.FirstOrDefault(c => (c.Question.Echoes ?? 0) >= EchoLimit && c.Question.Visits == 0);
        if (echo.Question is not null)
            return new Choice { Question = echo.Question, Score = echo.Score, Track = track, Reason = "echo" };
        if (rest.Count > 0 && rng() < cfg.DetourRate)
        {
            var i = (int)Math.Floor(rng() * rest.Count);
            var pick = i >= 0 && i < rest.Count ? rest[i] : top;
            return new Choice { Question = pick.Question, Score = pick.Score, Track = track, Reason = "detour" };
        }
        return new Choice { Question = top.Question, Score = top.Score, Track = track, Reason = "score" };
    }
}
