using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>
/// prompts.ts と legs/style.ts の golden (gen-prompts.ts が TS の本物から書き出したもの。書き出しの TS は Bun 版と一緒に消した) と、
/// C# の写しが同じ入力から 1 字も違わない文・同じ JSON を返すかを比べる
/// </summary>
[TestClass]
public sealed class PromptsGoldenTests
{
    private static string? _prevTz;

    private static string Dir => Path.Combine(AppContext.BaseDirectory, "golden", "prompts");

    private static JsonNode Load(string name) => JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, name)))!;

    [ClassInitialize]
    public static void SetTz(TestContext _)
    {
        // golden は TZ=Asia/Tokyo で書いた (頭に見せる時刻はローカル時刻)
        _prevTz = Environment.GetEnvironmentVariable("TZ");
        Environment.SetEnvironmentVariable("TZ", "Asia/Tokyo");
        TimeZoneInfo.ClearCachedData();
    }

    [ClassCleanup]
    public static void RestoreTz()
    {
        Environment.SetEnvironmentVariable("TZ", _prevTz);
        TimeZoneInfo.ClearCachedData();
    }

    public static IEnumerable<object[]> Cases() =>
        Load("cases.json").AsArray().Select(c => new object[] { c!["name"]!.GetValue<string>() });

    public static IEnumerable<object[]> Schemas() =>
        Load("schemas.json").AsObject().Select(kv => new object[] { kv.Key });

    [TestMethod(DisplayName = "時刻をローカル時刻 (Asia/Tokyo) で見せる")]
    public void Tz() => Assert.AreEqual("2026-10-24 21:39", Time.LocalStamp("2026-10-24T12:39:00.000Z"));

    [TestMethod(DisplayName = "答えの形が TS と同じ (キーの順も)")]
    [DynamicData(nameof(Schemas))]
    public void Schema(string name)
    {
        var want = Load("schemas.json")[name];
        JsonObject got = name switch
        {
            "EXPLORE_SCHEMA" => Prompts.ExploreSchema,
            "SEED_SCHEMA" => Prompts.SeedSchema,
            "REFLECT_SCHEMA" => Prompts.ReflectSchema,
            "SHRINK_SELF_SCHEMA" => Prompts.ShrinkSelfSchema,
            "PROFILE_SCHEMA" => Prompts.ProfileSchema,
            "CHAT_SCHEMA" => Prompts.ChatSchema,
            "CHAT_REWRITE_SCHEMA" => Prompts.ChatRewriteSchema,
            "CONVERSE_SCHEMA" => Prompts.ConverseSchema,
            "STRANGER_SCHEMA" => Prompts.StrangerSchema,
            "DIALOGUE_REPLY_SCHEMA" => Prompts.DialogueReplySchema,
            "DIALOGUE_FINAL_SCHEMA" => Prompts.DialogueFinalSchema,
            _ => throw new AssertFailedException(name),
        };
        Assert.AreEqual(Json.Stringify(want), Json.Stringify(got));
    }

    [TestMethod(DisplayName = "定数が TS と同じ")]
    public void Consts()
    {
        var c = Load("consts.json");
        int actualMax = Prompts.OwnerRepliesMax;
        string actualVoice = Prompts.XVoice;
        Assert.AreEqual(c["OWNER_REPLIES_MAX"]!.GetValue<int>(), actualMax);
        Assert.AreEqual(c["X_VOICE"]!.GetValue<string>(), actualVoice);
    }

    [TestMethod(DisplayName = "プロンプトと style の出力が TS と同じ")]
    [DynamicData(nameof(Cases))]
    public void Case(string name)
    {
        var c = Load("cases.json").AsArray().First(x => x!["name"]!.GetValue<string>() == name)!;
        var fn = c["fn"]!.GetValue<string>();
        var args = c["args"]!.AsArray();
        var want = c["out"];
        var got = Run(fn, args);
        if (want is JsonValue wv && wv.GetValueKind() == JsonValueKind.String)
        {
            Assert.IsNotNull(got);
            Assert.AreEqual(wv.GetValue<string>(), got.GetValue<string>());
        }
        else
        {
            var diff = Diff(want, got, "$");
            Assert.IsNull(diff, $"{diff}\nwant: {Json.Stringify(want)}\ngot:  {Json.Stringify(got)}");
        }
    }

    private static T A<T>(JsonArray args, int i, JsonTypeInfo<T> type) =>
        i < args.Count && args[i] is { } n ? n.Deserialize(type)! : default!;

    private static string S(JsonArray args, int i) => args[i]!.GetValue<string>();

    private static string? OptS(JsonArray args, int i) => i < args.Count && args[i] is { } n ? n.GetValue<string>() : null;

    private static JsonNode? Run(string fn, JsonArray a)
    {
        var g = GoldenJson.Default;
        return fn switch
        {
            "system" => Prompts.System(S(a, 0), S(a, 1), S(a, 2)),
            "explorePrompt" => Prompts.ExplorePrompt(
                A(a, 0, g.Question), S(a, 1), A(a, 2, g.WalkContext),
                A(a, 3, g.ListQuestion), A(a, 4, g.ListQuestion), A(a, 5, g.ListChatEntry)),
            "seedPrompt" => Prompts.SeedPrompt(S(a, 0), A(a, 1, g.WalkContext)),
            "reflectPrompt" => Prompts.ReflectPrompt(
                A(a, 0, g.ListNote), S(a, 1), A(a, 2, g.ListString), A(a, 3, g.ListString), A(a, 4, g.ListProposal),
                A(a, 5, g.ReflectX), ToShelf(A(a, 6, g.ShelfDto)), A(a, 7, g.ReflectTalk)),
            "shrinkSelfPrompt" => Prompts.ShrinkSelfPrompt(S(a, 0), a[1]!.GetValue<int>()),
            "profilePrompt" => Prompts.ProfilePrompt(A(a, 0, g.ListMaterial), A(a, 1, g.ListQuestion)),
            "chatRewritePrompt" => Prompts.ChatRewritePrompt(S(a, 0), A(a, 1, g.ListString)),
            "correctionsBlock" => Prompts.CorrectionsBlock(A(a, 0, g.ListOwnerCorrection), S(a, 1)),
            "chatPrompt" => Prompts.ChatPrompt(
                S(a, 0), A(a, 1, g.ListNote), A(a, 2, g.ListQuestion), S(a, 3), S(a, 4),
                OptS(a, 5) ?? "", OptS(a, 6) ?? "", A(a, 7, g.ListString)),
            "conversePrompt" => Prompts.ConversePrompt(A(a, 0, g.ListConversationView), a[1]!.GetValue<int>(), OptS(a, 2) ?? ""),
            "recentConversationsText" => Prompts.RecentConversationsText(A(a, 0, g.ListConversationView)),
            "strangerSystem" => Prompts.StrangerSystem(S(a, 0)),
            "strangerPrompt" => Prompts.StrangerPrompt(A(a, 0, g.ListDialogueTurn)),
            "dialogueSystem" => Prompts.DialogueSystem(S(a, 0), S(a, 1)),
            "dialoguePrompt" => Prompts.DialoguePrompt(
                A(a, 0, g.ListDialogueTurn), a[1]!.GetValue<bool>(), A(a, 2, g.ListString), OptS(a, 3), A(a, 4, g.ListString)),
            "openList" => Prompts.OpenList(
                A(a, 0, g.ListQuestion), a.Count > 1 && a[1] is { } m ? m.GetValue<int>() : null, A(a, 2, g.DictionaryStringNoteRef)),
            "recentNotesText" => Prompts.RecentNotesText(A(a, 0, g.ListNote)),
            "lintReply" => Strings(Style.LintReply(S(a, 0), A(a, 1, g.ListString), A(a, 2, g.ListString))),
            "sweepingSentences" => Strings(Style.SweepingSentences(A(a, 0, g.ListString))),
            "translationese" => Translationese(Style.Translationese(S(a, 0))),
            "countStyle" => CountStyle(Style.CountStyle(S(a, 0), A(a, 1, g.ListString))),
            "carriedPhrases" => new JsonArray([.. Style.CarriedPhrases(
                    A(a, 0, g.ListString),
                    a[1]!.AsArray().Select(s => (s!["label"]!.GetValue<string>(), s["text"]!.GetValue<string>())).ToList())
                .Select(x => (JsonNode)new JsonObject { ["reply"] = x.Reply, ["phrase"] = x.Phrase, ["from"] = x.From })]),
            "nearOpenings" => new JsonArray([.. Style.NearOpenings(A(a, 0, g.ListString), S(a, 1))
                .Select(x => (JsonNode)new JsonObject { ["reply"] = x.Reply, ["sentence"] = x.Sentence, ["line"] = x.Line, ["lead"] = x.Lead })]),
            "openingsAndClosings" => new JsonArray([.. Style.OpeningsAndClosings(A(a, 0, g.ListChatEntry), a.Count > 1 && a[1] is { } n ? n.GetValue<int>() : 20)
                .Select(x => (JsonNode)new JsonObject { ["at"] = x.At, ["first"] = x.First, ["last"] = x.Last })]),
            "styleComparison" => new JsonArray([.. Style.StyleComparison(A(a, 0, g.ListChatEntry), A(a, 1, g.ListString), A(a, 2, g.ListString))
                .Select(x => (JsonNode)new JsonObject
                {
                    ["label"] = x.Label,
                    ["n"] = x.N,
                    ["avg"] = new JsonObject(x.Avg.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
                    ["rewritten"] = x.Rewritten,
                    ["lostInRewrite"] = x.LostInRewrite,
                })]),
            _ => throw new AssertFailedException($"知らない関数 {fn}"),
        };
    }

    private static JsonArray Strings(IEnumerable<string> xs) => new([.. xs.Select(x => (JsonNode)x)]);

    private static JsonObject Translationese(Style.TranslationeseCount t) =>
        new() { ["anata"] = t.Anata, ["watashi"] = t.Watashi, ["katachi"] = t.Katachi };

    private static JsonObject CountStyle(Style.StyleCount s)
    {
        var o = new JsonObject();
        foreach (var (k, v) in s.Values()) o[k] = k == "asks" ? s.Asks : v;
        return o;
    }

    private static ReflectShelf? ToShelf(ShelfDto? d) => d is null
        ? null
        : new ReflectShelf
        {
            Questions = d.Questions,
            Similar = [.. d.Similar.Select(x => (x.A, x.B, x.Near))],
            Names = d.Names?.Select(x => (x.A, x.B, x.Name)).ToList(),
            Pull = d.Pull,
            Notes = d.Notes,
        };

    private static double Number(JsonValue v) =>
        double.Parse(v.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>違うところの説明 (同じなら null)。数は値で、ほかは字で比べる。キーの順も見る</summary>
    private static string? Diff(JsonNode? want, JsonNode? got, string path)
    {
        switch (want)
        {
            case null:
                return got is null ? null : $"{path}: want null";
            case JsonObject wo:
                if (got is not JsonObject go) return $"{path}: want object";
                var wk = wo.Select(kv => kv.Key).ToList();
                var gk = go.Select(kv => kv.Key).ToList();
                if (!wk.SequenceEqual(gk)) return $"{path}: keys {string.Join(",", wk)} / {string.Join(",", gk)}";
                foreach (var k in wk)
                    if (Diff(wo[k], go[k], $"{path}.{k}") is { } d) return d;
                return null;
            case JsonArray wa:
                if (got is not JsonArray ga) return $"{path}: want array";
                if (wa.Count != ga.Count) return $"{path}: length {wa.Count} / {ga.Count}";
                for (var i = 0; i < wa.Count; i++)
                    if (Diff(wa[i], ga[i], $"{path}[{i}]") is { } d) return d;
                return null;
            default:
                var w = (JsonValue)want;
                if (got is not JsonValue gv) return $"{path}: want value";
                if (w.GetValueKind() == JsonValueKind.Number)
                    return gv.GetValueKind() == JsonValueKind.Number && Number(w) == Number(gv)
                        ? null
                        : $"{path}: {w} / {gv}";
                return Json.Stringify(w) == Json.Stringify(gv) ? null : $"{path}: {Json.Stringify(w)} / {Json.Stringify(gv)}";
        }
    }
}

/// <summary>golden の入力の棚 (TS の組 [a, b, n] を { a, b, near } にしたもの)</summary>
internal sealed record ShelfDto
{
    public List<Question> Questions { get; set; } = [];
    public List<SimilarDto> Similar { get; set; } = [];
    public List<NameDto>? Names { get; set; }
    public ShelfPull Pull { get; set; } = new();
    public Dictionary<string, NoteRef>? Notes { get; set; }
}

internal sealed record SimilarDto(Question A, Question B, double Near);

internal sealed record NameDto(Question A, Question B, string Name);

/// <summary>golden の入力を読む (状態ファイルと同じ camelCase)</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Question))]
[JsonSerializable(typeof(List<Question>))]
[JsonSerializable(typeof(List<Note>))]
[JsonSerializable(typeof(List<ChatEntry>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(List<Proposal>))]
[JsonSerializable(typeof(List<OwnerCorrection>))]
[JsonSerializable(typeof(List<Material>))]
[JsonSerializable(typeof(List<ConversationView>))]
[JsonSerializable(typeof(List<DialogueTurn>))]
[JsonSerializable(typeof(Dictionary<string, NoteRef>))]
[JsonSerializable(typeof(WalkContext))]
[JsonSerializable(typeof(ReflectX))]
[JsonSerializable(typeof(ReflectTalk))]
[JsonSerializable(typeof(ShelfDto))]
internal sealed partial class GoldenJson : JsonSerializerContext;
