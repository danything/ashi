using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

// 仮のもの (guard 組の legs/guard.ts 待ち)
public sealed record DeliveredResult(List<OwnerCorrection> Ledger, List<string> Delivered);

public static partial class Guard
{
    public static (int Count, string? Oldest) UnsaidFixes(IReadOnlyList<OwnerCorrection>? list) => throw new NotImplementedException("guard 待ち");

    public static DeliveredResult MarkDelivered(IReadOnlyList<OwnerCorrection>? prev, JsonNode? ids, DateTimeOffset now, string? by = null) => throw new NotImplementedException("guard 待ち");

    public static List<string> OwnerHandles(Config cfg) => throw new NotImplementedException("guard 待ち");

    public static (int FromOwner, int Known, int Total) OwnerPull(IReadOnlyList<Question> qs, IEnumerable<string> ownerHandles) => throw new NotImplementedException("guard 待ち");

    public static (int Home, int Own, int Total, int Verify) StrangerLanding(IReadOnlyList<Question> qs, IEnumerable<string> ownerHandles) => throw new NotImplementedException("guard 待ち");
}
