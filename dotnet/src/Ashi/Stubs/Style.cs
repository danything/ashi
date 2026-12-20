using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

// 仮のもの (prompts 組の legs/style.ts 待ち)
public static partial class Style
{
    public sealed record OpeningAndClosing(string At, string First, string Last);

    public sealed record StyleGroup(string Label, int N, Dictionary<string, double> Avg, int Rewritten, int LostInRewrite);

    public static List<PhraseEntry> PhraseLedger(Store store) => throw new NotImplementedException("style 待ち");

    public static List<string> AddPhrases(Store store, JsonNode? raw, string from, DateTimeOffset now) => throw new NotImplementedException("style 待ち");

    public static List<OpeningAndClosing> OpeningsAndClosings(IEnumerable<ChatEntry> chats, int n = 20) => throw new NotImplementedException("style 待ち");

    public static List<StyleGroup> StyleComparison(IReadOnlyList<ChatEntry> chats, IReadOnlyList<string> phrases, IReadOnlyList<string>? owner = null) => throw new NotImplementedException("style 待ち");
}
