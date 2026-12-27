using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>会話の中で確かめずに受け入れた相手の話と、内省で指すための ID (m1 から)</summary>
public sealed record HeardClaim(string Id, Dialogue In, string Claim);

/// <summary>会話 Talks 本あたりの、型の言葉の数と自分について言ったことの数</summary>
public sealed record TalkRate(int Talks, double Patterns, double AboutSelf);

/// <summary>自己記述を渡さなかった会話と、同じ時期・同じ相手のモデルの渡した会話</summary>
public sealed record StrangerContrast(TalkRate Blind, TalkRate Sighted);

public static partial class Guard
{
    /// <summary>内省に並べる会話で、確かめずに受け入れた話に ID を振る (並べる順)</summary>
    public static List<HeardClaim> HeardClaims(IReadOnlyList<Dialogue> dialogues) =>
        dialogues.SelectMany(d => (d.Accepted ?? []).Select(c => (D: d, C: c))).Select((x, i) => new HeardClaim($"m{i + 1}", x.D, x.C)).ToList();

    /// <summary>内省の moved_by が指す話</summary>
    public static List<HeardClaim> MovedBy(JsonNode? raw, IReadOnlyList<HeardClaim> heard) =>
        Js.Arr(raw).Select(Js.Str).OfType<string>().Select(Js.Trim).Distinct()
            .Select(id => heard.FirstOrDefault(h => h.Id == id)).OfType<HeardClaim>().Take(3).ToList();

    /// <summary>考えを動かした話のうち、まだ問いになっていない最初の 1 本を確かめの借りにする</summary>
    public static Question? MovedQuestion(IReadOnlyList<HeardClaim> moved, List<Question> qs, Config cfg, DateTimeOffset now)
    {
        foreach (var h in moved)
        {
            var got = AcceptNewQuestions(
                ClaimQuestions([h.Claim], "", $"{h.In.Field}の話し相手から聞いて、考えを動かした話"),
                qs, cfg with { MaxNewQuestions = 1 }, null, now, new QuestionFrom("stranger", $"{h.In.Model}:{h.In.Field}"));
            if (got.Count > 0) return got[0] with { Verify = true, VerifyKind = "moved" };
        }
        return null;
    }

    /// <summary>
    /// 自己記述を渡さなかった会話と渡した会話の比べ。渡さない会話を始めてからの、いちばん新しい会話と
    /// 同じ相手のモデルのものだけを数える。どちらかが無ければ null
    /// </summary>
    /// <param name="dialogues">新しい順 (Store.RecentDialogues)</param>
    public static StrangerContrast? CompareStrangers(IReadOnlyList<Dialogue> dialogues)
    {
        if (dialogues.Count == 0) return null;
        var same = dialogues.Where(d => d.Model == dialogues[0].Model).ToList();
        same = same.Take(same.FindLastIndex(d => d.Blind == true) + 1).ToList();
        static TalkRate Rate(List<Dialogue> ds) => new(
            ds.Count,
            ds.Average(d => (double)(d.PatternsByReply ?? []).Sum(r => r.Hits.Sum(h => h.Count))),
            ds.Average(d => (double)(d.AboutSelf?.Count ?? 0)));
        var blind = same.Where(d => d.Blind == true).ToList();
        var sighted = same.Where(d => d.Blind != true).ToList();
        return blind.Count == 0 || sighted.Count == 0 ? null : new StrangerContrast(Rate(blind), Rate(sighted));
    }
}
