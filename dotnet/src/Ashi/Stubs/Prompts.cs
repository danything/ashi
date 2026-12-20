using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi;

// 仮のもの (prompts 組の prompts.ts 待ち)。名前と引数の形だけ。束ねるときに消す
public static partial class Prompts
{
    public static string XVoice => throw new NotImplementedException();
    public static string System(string core, string self, string owner) => throw new NotImplementedException();
    public static string RecentNotesText(List<Note> notes) => throw new NotImplementedException();
    public static JsonObject ConverseSchema => throw new NotImplementedException();
    public static string ConversePrompt(IReadOnlyList<XConversation> convs, int remainingReplies, string news = "") => throw new NotImplementedException();
    public static string StrangerSystem(string field) => throw new NotImplementedException();
    public static JsonObject StrangerSchema => throw new NotImplementedException();
    public static string StrangerPrompt(IReadOnlyList<DialogueTurn> turns) => throw new NotImplementedException();
    public static string DialogueSystem(string core, string self) => throw new NotImplementedException();
    public static string DialoguePrompt(IReadOnlyList<DialogueTurn> turns, bool final, IReadOnlyList<string>? marked = null, string? spot = null, IReadOnlyList<string>? sweeping = null) => throw new NotImplementedException();
    public static JsonObject DialogueReplySchema => throw new NotImplementedException();
    public static JsonObject DialogueFinalSchema => throw new NotImplementedException();
    public static JsonObject ChatSchema => throw new NotImplementedException();
    public static JsonObject ChatRewriteSchema => throw new NotImplementedException();
    public static string ChatPrompt(string message, List<Note> notes, List<Question> questions, string feeds, string blockers, string news = "", string corrections = "", IReadOnlyList<string>? phrases = null) => throw new NotImplementedException();
    public static string ChatRewritePrompt(string reply, IReadOnlyList<string> problems) => throw new NotImplementedException();
    public static string CorrectionsBlock(List<OwnerCorrection> all, string mode) => throw new NotImplementedException();
}
