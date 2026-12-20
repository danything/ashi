using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

// 仮のもの (prompts 組の legs/style.ts 待ち)。名前と引数の形だけ。束ねるときに消す
public static partial class Style
{
    public static Regex Sweeping => throw new NotImplementedException();
    public static List<PhraseEntry> PhraseLedger(Store store) => throw new NotImplementedException();
    public static List<string> AddPhrases(Store store, JsonNode? raw, string from, DateTimeOffset now) => throw new NotImplementedException();
    public static List<string> SweepingSentences(IReadOnlyList<string> texts) => throw new NotImplementedException();
    public static List<CarriedPhrase> CarriedPhrases(IReadOnlyList<string> replies, IReadOnlyList<(string Label, string Text)> sources) => throw new NotImplementedException();
    public static List<CarriedNear> NearOpenings(IReadOnlyList<string> replies, string self) => throw new NotImplementedException();
    public static List<string> LintReply(string reply, IReadOnlyList<string> phrases, IReadOnlyList<string> previous) => throw new NotImplementedException();
}
