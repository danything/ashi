using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Ashi.Core;

// 状態ファイルの型 (state.ts と legs の型)。
//
// - 項目名は Bun 版と同じ (camelCase は StateJson の名前の決まりで付く)。無い値は null で、書くときに落とす
// - 文字の列挙 ("open" など) は string のまま持つ (知らない値が来ても読めて、そのまま書き戻せるように)
// - 知らない項目は Extra に入れてそのまま書き戻す (前の版や手で足した項目を消さない)
// - JS のオブジェクトと同じく、== と Equals は同じもの (参照) かどうかを見る。写しは `with` で作る

/// <summary>参照で比べるための決まり文句をまとめる印</summary>
public interface IStateRecord;

public sealed record Question : IStateRecord
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string Theme { get; set; } = "";
    /// <summary>owner / self。系統を足す前の問いは self (Store.Questions が埋める)</summary>
    public string Track { get; set; } = "self";
    public double Interest { get; set; }
    public double Importance { get; set; }
    public double Feasibility { get; set; }
    /// <summary>open / answered / dropped / parked</summary>
    public string Status { get; set; } = "open";
    public int Visits { get; set; }
    public string CreatedAt { get; set; } = "";
    public string? LastVisitedAt { get; set; }
    /// <summary>explore / seed / profile / chat / x / stranger</summary>
    public string? Source { get; set; }
    public string? Via { get; set; }
    public int? Echoes { get; set; }
    public bool? Verify { get; set; }
    /// <summary>pushback / spot / sweeping / retract / moved</summary>
    public string? VerifyKind { get; set; }
    public string? PairOf { get; set; }
    /// <summary>確かめの問いの元の返事の、言った文 (主張と同じなら無し)</summary>
    public string? Quote { get; set; }
    /// <summary>この問いの結果で一緒に閉じる言い方 (同じ文から出た主張・この主張を含む複合文)</summary>
    public List<string>? Covers { get; set; }
    public int? Promised { get; set; }
    public string? MergedInto { get; set; }
    public string? AnsweredBy { get; set; }
    public int? Reestimated { get; set; }
    /// <summary>holds / secondary (二次資料で合う、一次は未読) / overstated / wrong / unreadable</summary>
    public string? VerifyResult { get; set; }
    public string? VerifyNote { get; set; }
    public int? Misses { get; set; }
    public int? BlankNotes { get; set; }
    /// <summary>道具の不調で空振りし、約束の先回しを取っておいた回数 (Misses にも数えてある)</summary>
    public int? Stalls { get; set; }
    /// <summary>道具が戻るのを待つ間、選ばない</summary>
    public string? RetryAfter { get; set; }
    /// <summary>前提の PR・issue の状態が変わって、書き直したか手放した理由</summary>
    public string? PremiseNote { get; set; }
    /// <summary>足が数日おきに見に行く先と、その結果</summary>
    public Watch? Watch { get; set; }
    public List<string>? SearchedWhere { get; set; }
    /// <summary>別の問いを歩いたノートにあった、途中の手がかり (内省の clues)</summary>
    public List<Clue>? Clues { get; set; }
    public string? ParentId { get; set; }
    public QuestionOrigin? Origin { get; set; }
    public string? RepliedAt { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Question? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Watch : IStateRecord
{
    public string Url { get; set; } = "";
    public string LookFor { get; set; } = "";
    public int Days { get; set; }
    public int Times { get; set; }
    public string NextAt { get; set; } = "";
    public List<Sighting> Seen { get; set; } = [];

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Watch? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Sighting : IStateRecord
{
    public string At { get; set; } = "";
    /// <summary>文字があったか。読めなかったら null</summary>
    public bool? Found { get; set; }
    /// <summary>見つけた所の前後の文字、または読めなかった理由</summary>
    public string? Note { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Sighting? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Clue : IStateRecord
{
    public string NoteId { get; set; } = "";
    public string Text { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Clue? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record QuestionOrigin : IStateRecord
{
    public string ConversationId { get; set; } = "";
    public string ReplyId { get; set; } = "";
    public string Username { get; set; } = "";
    public string Claim { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(QuestionOrigin? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Note : IStateRecord
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Theme { get; set; } = "";
    public string QuestionId { get; set; } = "";
    public string Summary { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public bool? Blind { get; set; }
    public int? Shallow { get; set; }
    /// <summary>TS では `incomplete?: true`。false は書かない</summary>
    public bool? Incomplete { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Note? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Proposal : IStateRecord
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Why { get; set; } = "";
    public string Idea { get; set; } = "";
    /// <summary>open / filed / dismissed / done</summary>
    public string Status { get; set; } = "open";
    public int Count { get; set; }
    public string CreatedAt { get; set; } = "";
    public string LastAt { get; set; } = "";
    public string? IssueUrl { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Proposal? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record BridgeIdea : IStateRecord
{
    public string Id { get; set; } = "";
    public string? FromNoteId { get; set; }
    public string ToTheme { get; set; } = "";
    public string Idea { get; set; } = "";
    public string CreatedAt { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(BridgeIdea? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>Ashi の X アカウント。トークンは足だけが使い、頭にも画面にも出さない</summary>
public sealed record XAccount : IStateRecord
{
    public string UserId { get; set; } = "";
    public string Username { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public string ExpiresAt { get; set; } = "";
    public string ConnectedAt { get; set; } = "";
    public string? LastMentionId { get; set; }
    public string? LastMentionsAt { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(XAccount? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record XMessage : IStateRecord
{
    public string Id { get; set; } = "";
    public string AuthorId { get; set; } = "";
    public string Username { get; set; } = "";
    public string Text { get; set; } = "";
    public string At { get; set; } = "";
    public bool ByAshi { get; set; }
    public string? ReplyTo { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(XMessage? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record XConversation : IStateRecord
{
    public string Id { get; set; } = "";
    public List<XMessage> Messages { get; set; } = [];
    public List<string> Pending { get; set; } = [];
    public string LastAt { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(XConversation? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record XCleanup : IStateRecord
{
    public int Total { get; set; }
    public List<string> Remaining { get; set; } = [];
    public int Deleted { get; set; }
    public List<string> Failed { get; set; } = [];
    public string StartedAt { get; set; } = "";
    public string? LastRunAt { get; set; }
    public string? LastError { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(XCleanup? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Source : IStateRecord
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>paste / url / feed</summary>
    public string Kind { get; set; } = "paste";
    public string? Url { get; set; }
    public string? FeedId { get; set; }
    public string CreatedAt { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Source? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Stance : IStateRecord
{
    public string At { get; set; } = "";
    public string Text { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Stance? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>持ち主に渡すものの台帳の 1 件 (Walk.ownerCorrections)</summary>
public sealed record OwnerCorrection : IStateRecord
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string At { get; set; } = "";
    public string? QuestionId { get; set; }
    /// <summary>answer のときだけ</summary>
    public string? Kind { get; set; }
    public string? DeliveredAt { get; set; }
    /// <summary>read のときだけ</summary>
    public string? DeliveredBy { get; set; }
    public string? ChatAt { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(OwnerCorrection? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record SettledConflict : IStateRecord
{
    public string Verdict { get; set; } = "";
    public string NoteId { get; set; } = "";
    public string At { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(SettledConflict? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>baseline.ts の Tally</summary>
public sealed record Tally : IStateRecord
{
    public double Hits { get; set; }
    public double Total { get; set; }
    public double Docs { get; set; }
    public double? Carried { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Tally? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>baseline.ts の BaselineTotals</summary>
public sealed record BaselineTotals : IStateRecord
{
    public string Since { get; set; } = "";
    public int Count { get; set; }
    public Tally Mine { get; set; } = new();
    public Tally Blind { get; set; } = new();
    public Tally BlindClean { get; set; } = new();
    public Tally Questions { get; set; } = new();

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(BaselineTotals? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record LastSelf : IStateRecord
{
    public string At { get; set; } = "";
    /// <summary>saved / unchanged / rejected / missing</summary>
    public string Result { get; set; } = "";
    public int? Length { get; set; }
    public int Declared { get; set; }
    public List<string>? Unapplied { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(LastSelf? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Paused : IStateRecord
{
    public string At { get; set; } = "";
    public string By { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Paused? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Walk : IStateRecord
{
    public int Steps { get; set; }
    /// <summary>新しいものが先頭</summary>
    public List<string> RecentThemes { get; set; } = [];
    /// <summary>新しい順。owner / self</summary>
    public List<string>? RecentTracks { get; set; }
    public int LastReflectStep { get; set; }
    public int LastProfileStep { get; set; }
    public int ProfiledMaterials { get; set; }
    public List<string> CrawlRequests { get; set; } = [];
    public List<string>? Intentions { get; set; }
    public List<Stance>? Stances { get; set; }
    public int? SelfWalks { get; set; }
    /// <summary>よそ者と話した回数 (自己記述を渡さない順番を数える。blindEvery が 0 の間は数えない)</summary>
    public int? StrangerTalks { get; set; }
    public List<string>? SelfPatterns { get; set; }
    public List<OwnerCorrection>? OwnerCorrections { get; set; }
    public string? LastBaselineDay { get; set; }
    public List<List<string>>? WalkGroups { get; set; }
    public Dictionary<string, SettledConflict>? SettledConflicts { get; set; }
    public Dictionary<string, int>? CitationStreaks { get; set; }
    public BaselineTotals? BaselineTotals { get; set; }
    public LastSelf? LastSelf { get; set; }
    public string? SleepingUntil { get; set; }
    public Paused? Paused { get; set; }
    public string CoreHash { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Walk? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record TaskUsage : IStateRecord
{
    public long Calls { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long CacheReadTokens { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(TaskUsage? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Budget : IStateRecord
{
    /// <summary>ローカル時刻の YYYY-MM-DD</summary>
    public string Day { get; set; } = "";
    public double SpentUsd { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public int? Steps { get; set; }
    public double? XUsd { get; set; }
    public int? XPosts { get; set; }
    public int? XReplies { get; set; }
    public long? CacheReadTokens { get; set; }
    public long? CacheWriteTokens { get; set; }
    public Dictionary<string, TaskUsage>? ByTask { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Budget? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>blockers.ts の BlockerRecord (Blockage に出どころと回数を足したもの)</summary>
public sealed record BlockerRecord : IStateRecord
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Remedy { get; set; } = "";
    public string? Detail { get; set; }
    /// <summary>head / feed / fetch / report / x</summary>
    public string Source { get; set; } = "";
    public string FirstAt { get; set; } = "";
    public string LastAt { get; set; } = "";
    public int Count { get; set; }
    public string? ResolvedAt { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(BlockerRecord? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>feeds.ts の FeedState</summary>
public sealed record FeedState : IStateRecord
{
    public string? LastCrawledAt { get; set; }
    public int LastNew { get; set; }
    public string? LastError { get; set; }
    public List<string> Seen { get; set; } = [];

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(FeedState? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>style.ts の PhraseEntry</summary>
public sealed record PhraseEntry : IStateRecord
{
    public string Text { get; set; } = "";
    /// <summary>owner / seed / edit</summary>
    public string From { get; set; } = "";
    public string At { get; set; } = "";
    /// <summary>訳調 / 口ぐせ</summary>
    public string? Kind { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(PhraseEntry? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record NewsItem : IStateRecord
{
    public string Title { get; set; } = "";
    public string At { get; set; } = "";
    public string Source { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(NewsItem? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record NewsState : IStateRecord
{
    public string? LastAt { get; set; }
    public List<NewsItem> Items { get; set; } = [];

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(NewsState? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record DialogueTurn : IStateRecord
{
    /// <summary>stranger / ashi</summary>
    public string By { get; set; } = "";
    public string Text { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(DialogueTurn? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record PatternHit : IStateRecord
{
    public string Word { get; set; } = "";
    public bool FirstReply { get; set; }
    public bool StrangerFirst { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(PatternHit? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record WordCount : IStateRecord
{
    public string Word { get; set; } = "";
    public int Count { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(WordCount? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record ReplyPatterns : IStateRecord
{
    public int Reply { get; set; }
    public List<WordCount> Hits { get; set; } = [];

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(ReplyPatterns? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Retracted : IStateRecord
{
    public string Mine { get; set; } = "";
    public string Because { get; set; } = "";
    /// <summary>出典 / 確度 / なし</summary>
    public string? Backing { get; set; }
    /// <summary>TS では `checkable?: false`。true は書かない</summary>
    public bool? Checkable { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Retracted? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record CarriedPhrase : IStateRecord
{
    public int Reply { get; set; }
    public string Phrase { get; set; } = "";
    public string From { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(CarriedPhrase? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record CarriedNear : IStateRecord
{
    public int Reply { get; set; }
    public string Sentence { get; set; } = "";
    public string Line { get; set; } = "";
    public bool Lead { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(CarriedNear? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record SpotCheck : IStateRecord
{
    public string Sentence { get; set; } = "";
    public string Claim { get; set; } = "";
    public string? Duplicate { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(SpotCheck? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>よそ者との対話 1 回分 (dialogues.jsonl の 1 行)</summary>
public sealed record Dialogue : IStateRecord
{
    public string At { get; set; } = "";
    public string Model { get; set; } = "";
    public string Field { get; set; } = "";
    /// <summary>自己記述を渡さずに話した (対照)</summary>
    public bool? Blind { get; set; }
    public List<DialogueTurn> Turns { get; set; } = [];
    public List<string> Added { get; set; } = [];
    public string Takeaway { get; set; } = "";
    public List<string>? Accepted { get; set; }
    public List<string>? AboutSelf { get; set; }
    public List<string>? PushedBack { get; set; }
    public List<Retracted>? Retracted { get; set; }
    public List<CarriedPhrase>? Carried { get; set; }
    public List<CarriedNear>? CarriedNear { get; set; }
    public List<string>? Sweeping { get; set; }
    public SpotCheck? Spot { get; set; }
    public List<PatternHit>? Patterns { get; set; }
    public List<ReplyPatterns>? PatternsByReply { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(Dialogue? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>持ち主との対話 1 通 (chat.jsonl の 1 行)</summary>
public sealed record ChatEntry : IStateRecord
{
    public string At { get; set; } = "";
    public string By { get; set; } = "";
    public string Question { get; set; } = "";
    public string Reply { get; set; } = "";
    public List<string>? Added { get; set; }
    public List<string>? Notes { get; set; }
    public List<string>? Lint { get; set; }
    public bool? Rewritten { get; set; }
    public string? Draft { get; set; }
    public List<string>? Sweeping { get; set; }
    public double Usd { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(ChatEntry? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>self-history.jsonl の 1 行</summary>
public sealed record SelfVersion : IStateRecord
{
    public string At { get; set; } = "";
    public string Text { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    public bool Equals(SelfVersion? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>
/// log.jsonl の 1 行 ({ at, event, ...data })。中身は出来事ごとに違うので JsonObject のまま持つ
/// </summary>
public sealed class LogEntry(JsonObject raw)
{
    public JsonObject Raw { get; } = raw;
    public string At => Raw["at"]?.GetValue<string>() ?? "";
    public string Event => Raw["event"]?.GetValue<string>() ?? "";
    public JsonNode? this[string key] => Raw[key];
}
