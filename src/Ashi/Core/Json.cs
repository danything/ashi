using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Ashi.Core;

/// <summary>
/// 状態ファイルの JSON。Bun 版と同じ形 (`JSON.stringify(v, null, "\t")`) で書く:
/// 名前は camelCase、無い値 (null) は書かない、字下げはタブ 1 つ、日本語はそのまま。
/// 型は <see cref="StateJson"/> に足す (AOT なので反射では読まない)。
/// 揃えるのは意味まで (バイトまでは揃えない): 絵文字など BMP の外の字・書式の字 (ZWJ など)・U+2028/2029 は
/// \uXXXX で書き、1e-7 は 1E-07 と書く。どちらも JSON として同じ値で、Bun 版も .NET 版もそのまま読める。
/// </summary>
public static class Json
{
    private static readonly JavaScriptEncoder Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;

    /// <summary>ファイルに書く形 (タブで字下げ)</summary>
    public static readonly StateJson Pretty = new(new JsonSerializerOptions(StateJson.Default.Options)
    {
        Encoder = Encoder,
        WriteIndented = true,
        IndentCharacter = '\t',
        IndentSize = 1,
    });

    /// <summary>1 行の形 (jsonl・Cookie・頭に見せる JSON)</summary>
    public static readonly StateJson Line = new(new JsonSerializerOptions(StateJson.Default.Options)
    {
        Encoder = Encoder,
        WriteIndented = false,
    });

    private static readonly JsonSerializerOptions NodeLine = new() { Encoder = Encoder };
    private static readonly JsonSerializerOptions NodePretty = new()
    {
        Encoder = Encoder,
        WriteIndented = true,
        IndentCharacter = '\t',
        IndentSize = 1,
    };

    public static string Stringify<T>(T value, JsonTypeInfo<T> type) => JsonSerializer.Serialize(value, type);

    /// <summary>JsonNode を 1 行で (JSON.stringify(v))</summary>
    public static string Stringify(JsonNode? node) => node?.ToJsonString(NodeLine) ?? "null";

    /// <summary>JsonNode をタブの字下げで (JSON.stringify(v, null, "\t"))</summary>
    public static string StringifyPretty(JsonNode? node) => node?.ToJsonString(NodePretty) ?? "null";

    /// <summary>型付きの値を JsonNode にする (ログの data を組むときなど)</summary>
    public static JsonNode? Node<T>(T value, JsonTypeInfo<T> type) => JsonSerializer.SerializeToNode(value, type);

    /// <summary>JSON の文字列を読む。壊れていれば null</summary>
    public static JsonNode? TryParse(string text)
    {
        try { return JsonNode.Parse(text); }
        catch (JsonException) { return null; }
    }

    /// <summary>文字列の JSON から JsonObject (頭に渡す答えの形などを書くため)</summary>
    public static JsonObject Obj(string json) =>
        JsonNode.Parse(json) as JsonObject ?? throw new ArgumentException("JSON のオブジェクトではない", nameof(json));
}

/// <summary>
/// 状態ファイルの型。足すときは <c>[JsonSerializable(typeof(...))]</c> を足す。
/// 名前は camelCase (Bun 版の項目名と同じ)。違う名前の項目は <c>[JsonPropertyName]</c> で。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(Config))]
[JsonSerializable(typeof(List<Question>))]
[JsonSerializable(typeof(List<Note>))]
[JsonSerializable(typeof(List<Proposal>))]
[JsonSerializable(typeof(List<BridgeIdea>))]
[JsonSerializable(typeof(List<Source>))]
[JsonSerializable(typeof(List<PhraseEntry>))]
[JsonSerializable(typeof(List<XConversation>))]
[JsonSerializable(typeof(XAccount))]
[JsonSerializable(typeof(XCleanup))]
[JsonSerializable(typeof(NewsState))]
[JsonSerializable(typeof(Walk))]
[JsonSerializable(typeof(Budget))]
[JsonSerializable(typeof(Dictionary<string, BlockerRecord>))]
[JsonSerializable(typeof(Dictionary<string, FeedState>))]
[JsonSerializable(typeof(ChatEntry))]
[JsonSerializable(typeof(Dialogue))]
[JsonSerializable(typeof(SelfVersion))]
[JsonSerializable(typeof(Usage))]
[JsonSerializable(typeof(JsonNode))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(List<int>))]
[JsonSerializable(typeof(List<double>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, int>))]
[JsonSerializable(typeof(Dictionary<string, double>))]
public sealed partial class StateJson : JsonSerializerContext;
