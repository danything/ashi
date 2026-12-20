using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

// 仮のもの (guard 組の legs/guard.ts 待ち)。名前と引数の形だけ。束ねるときに消す

/// <summary>頭が出した新しい問い (中身は確かめる前なので unknown = JsonNode)</summary>
public sealed record RawQuestion
{
    public JsonNode? Text { get; set; }
    public JsonNode? Theme { get; set; }
    public JsonNode? Interest { get; set; }
    public JsonNode? Importance { get; set; }
    public JsonNode? Feasibility { get; set; }
    public JsonNode? Track { get; set; }
}

/// <summary>問いの出どころ (source: explore / seed / profile / chat / x / stranger)</summary>
public sealed record QuestionFrom(string Source, string? Via = null);

public static partial class Guard
{
    public static List<Question> AcceptNewQuestions(IReadOnlyList<RawQuestion>? raw, List<Question> existing, Config cfg, string? parentId, DateTimeOffset now, QuestionFrom? from = null) => throw new NotImplementedException();
    public static List<Question> TrimOpenQuestions(List<Question> qs, Config cfg) => throw new NotImplementedException();
    public static double Allowance(Budget b, Config cfg) => throw new NotImplementedException();
    public static List<string> AcceptClaims(JsonNode? v) => throw new NotImplementedException();
    public static List<string> MarkedClaims(IReadOnlyList<string> texts) => throw new NotImplementedException();
    public static List<string> MergeClaims(List<string> declared, List<string> marked) => throw new NotImplementedException();
    public static bool SameClaim(string a, string b) => throw new NotImplementedException();
    public static List<(string, string)> RetractionPairs(IReadOnlyList<string> claims) => throw new NotImplementedException();
    public static List<RawQuestion> ClaimQuestions(IReadOnlyList<string> claims, string where, string? label = null) => throw new NotImplementedException();
    public static List<PatternHit> PatternHits(IReadOnlyList<DialogueTurn> turns, IReadOnlyList<string> patterns) => throw new NotImplementedException();
    public static List<ReplyPatterns> PatternsByReply(IReadOnlyList<DialogueTurn> turns, IReadOnlyList<string> patterns) => throw new NotImplementedException();
    public static List<OwnerCorrection> PendingCorrections(List<OwnerCorrection>? list) => throw new NotImplementedException();
    public static (List<OwnerCorrection> Ledger, List<string> Delivered) MarkDelivered(List<OwnerCorrection>? prev, JsonNode? ids, DateTimeOffset now, string? by = null) => throw new NotImplementedException();
    public static List<Stance> AddStances(List<Stance>? prev, JsonNode? v, DateTimeOffset now) => throw new NotImplementedException();
    public static (List<Proposal> Proposals, List<string> Added) AcceptProposals(JsonNode? raw, List<Proposal> existing, DateTimeOffset now) => throw new NotImplementedException();
    public static (int FromOwner, int Known) OwnerPull(List<Question> qs, IReadOnlyList<string> owners) => throw new NotImplementedException();
    public static List<Question> GroupMates(Question q, List<List<string>>? groups, List<Question> all) => throw new NotImplementedException();
}
