using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi;

// prompts.ts の型。頭に見せる材料 (足が組む) と、頭の答え (snake_case の項目、HeadJson で読む)

/// <summary>ノートの ID と題 ({ id, title })。答えのノート・後のノートなど</summary>
public sealed record NoteRef
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";

    public bool Equals(NoteRef? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>問いの ID と文 ({ id, text })</summary>
public sealed record QuestionRef
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";

    public bool Equals(QuestionRef? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>橋の候補 ({ toTheme, idea })</summary>
public sealed record BridgeView
{
    public string ToTheme { get; set; } = "";
    public string Idea { get; set; } = "";

    public bool Equals(BridgeView? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>歩き・問い探しのときに足が添える材料</summary>
public sealed record WalkContext
{
    public List<Note> Notes { get; set; } = [];
    public List<Question> Questions { get; set; } = [];
    public string Feeds { get; set; } = "";
    /// <summary>直近の内省で決めた「次の一歩」</summary>
    public List<string> Intentions { get; set; } = [];
    /// <summary>橋の候補</summary>
    public List<BridgeView> Bridges { get; set; } = [];
    /// <summary>直近に歩いたテーマ (新しい順、問い探しは除く)</summary>
    public List<string> RecentThemes { get; set; } = [];
    /// <summary>いま休ませているテーマ</summary>
    public List<string> Resting { get; set; } = [];
    /// <summary>テーマごとの開いた問いの上限</summary>
    public int? MaxOpenPerTheme { get; set; }

    public bool Equals(WalkContext? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>持ち主の発言 (chat) か、持ち主が書いたもの・渡したもの (source)</summary>
public sealed record Material
{
    /// <summary>chat / source</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";

    public bool Equals(Material? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record ConversationMessage
{
    public string Id { get; set; } = "";
    public string Username { get; set; } = "";
    public string Text { get; set; } = "";
    public bool ByAshi { get; set; }

    public bool Equals(ConversationMessage? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>X の会話を頭に見せる形</summary>
public sealed record ConversationView
{
    /// <summary>状態の会話 (conversations.json) から、プロンプトに渡す形へ</summary>
    public static ConversationView Of(Core.XConversation c) => new()
    {
        Id = c.Id,
        Messages = c.Messages.Select(m => new ConversationMessage { Id = m.Id, Username = m.Username, Text = m.Text, ByAshi = m.ByAshi }).ToList(),
        Pending = c.Pending,
    };

    public string Id { get; set; } = "";
    public List<ConversationMessage> Messages { get; set; } = [];
    public List<string> Pending { get; set; } = [];

    public bool Equals(ConversationView? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>内省に渡す X の材料</summary>
public sealed record ReflectX
{
    public string Conversations { get; set; } = "";
    public bool CanPost { get; set; }
    public bool CanReply { get; set; }
    public List<Question> Promises { get; set; } = [];
    /// <summary>足の記録で元の会話に返した約束 (新しい順、数件)</summary>
    public List<Question>? Returned { get; set; }

    public bool Equals(ReflectX? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record ShelfPull
{
    public int FromOwner { get; set; }
    public int Known { get; set; }
    public int Total { get; set; }

    public bool Equals(ShelfPull? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>内省の棚卸しの材料</summary>
public sealed record ReflectShelf
{
    public List<Question> Questions { get; set; } = [];
    public List<(Question A, Question B, double Near)> Similar { get; set; } = [];
    /// <summary>確かめの借りと、同じ固有名を含むほかの開いた問いの組 (guard.ts の namePairs)</summary>
    public List<(Question A, Question B, string Name)>? Names { get; set; }
    public ShelfPull Pull { get; set; } = new();
    public Dictionary<string, NoteRef>? Notes { get; set; }

    public bool Equals(ReflectShelf? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>内省に見せる持ち主との対話 ({ at, question, reply })</summary>
public sealed record ChatView
{
    public string At { get; set; } = "";
    public string Question { get; set; } = "";
    public string Reply { get; set; } = "";

    public bool Equals(ChatView? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record HandoffChats
{
    public int Count { get; set; }
    public string? LastAt { get; set; }

    public bool Equals(HandoffChats? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>持ち主に渡すものの台帳 (ReflectTalk.handoffs)</summary>
public sealed record Handoffs
{
    /// <summary>まだ渡していないもの (id・text・at・kind・questionId を見る)</summary>
    public List<OwnerCorrection> Pending { get; set; } = [];
    /// <summary>まだ渡していないものを、指している持ち主への返事ごとに束ねたもの (guard.ts の groupCorrections)</summary>
    public List<CorrectionGroup>? Groups { get; set; }
    /// <summary>訂正の ID ごとに、置いた日より後に書いた同じ件のノート (guard.ts の correctionFollowups)</summary>
    public Dictionary<string, List<NoteRef>>? Later { get; set; }
    /// <summary>前回の内省の後に渡したもの (id・text・at・deliveredAt・deliveredBy を見る)</summary>
    public List<OwnerCorrection> Delivered { get; set; } = [];
    public HandoffChats Chats { get; set; } = new();
    /// <summary>first / relevant</summary>
    public string? Mode { get; set; }

    public bool Equals(Handoffs? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record ClaimNote
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public bool Sourced { get; set; }
    public double Near { get; set; }

    public bool Equals(ClaimNote? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Followup
{
    public string At { get; set; } = "";
    public string Question { get; set; } = "";
    public string Reply { get; set; } = "";
    public List<NoteRef> Later { get; set; } = [];
    /// <summary>TS では `recent?: true`</summary>
    public bool? Recent { get; set; }

    public bool Equals(Followup? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Landing
{
    public int Home { get; set; }
    public int Own { get; set; }
    public int Total { get; set; }
    public int? Verify { get; set; }

    public bool Equals(Landing? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record TrailStep
{
    public string? QuestionId { get; set; }
    public string Question { get; set; } = "";
    public string Theme { get; set; } = "";
    /// <summary>note / none / parked</summary>
    public string Result { get; set; } = "";
    public bool Promised { get; set; }

    public bool Equals(TrailStep? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record MissingPromise
{
    public string Id { get; set; } = "";
    public string Why { get; set; } = "";

    public bool Equals(MissingPromise? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>前回の内省からの足どりと、次の一歩に書いた問い ID の照合</summary>
public sealed record Trail
{
    public List<TrailStep> Steps { get; set; } = [];
    public List<string> Promised { get; set; } = [];
    public List<string> Kept { get; set; } = [];
    public int Unmatched { get; set; }
    /// <summary>次の一歩に書いたのに歩かれなかった問いと、その理由</summary>
    public List<MissingPromise>? Missing { get; set; }

    public bool Equals(Trail? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record BlindNotes
{
    public List<Note> Blind { get; set; } = [];
    public List<Note> Sighted { get; set; } = [];

    public bool Equals(BlindNotes? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>型の当たり率の基準線 1 回分 (内省に見せる形)</summary>
public sealed record BaselineView
{
    public string At { get; set; } = "";
    public List<string> Patterns { get; set; } = [];
    public Tally External { get; set; } = new();
    public Tally Blind { get; set; } = new();
    public Tally Mine { get; set; } = new();
    public Tally? Questions { get; set; }
    public Tally? BlindQuestions { get; set; }
    public Tally? BlindClean { get; set; }

    public bool Equals(BaselineView? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record Debts
{
    public List<Question> Open { get; set; } = [];
    public List<Question> Closed { get; set; } = [];
    public Dictionary<string, NoteRef>? Notes { get; set; }

    public bool Equals(Debts? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record SelfCited
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Line { get; set; } = "";
    public List<NoteRef> Later { get; set; } = [];

    public bool Equals(SelfCited? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record SelfVersionStats
{
    public string At { get; set; } = "";
    public int Sentences { get; set; }
    public int Hedges { get; set; }
    public int Asserts { get; set; }

    public bool Equals(SelfVersionStats? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>自己記述の移り変わり。最初の版の本文と、版ごとのぼかし・言い切りの数 (古い順)</summary>
public sealed record SelfEvolution
{
    public SelfVersion? First { get; set; }
    public List<SelfVersionStats> Versions { get; set; } = [];

    public bool Equals(SelfEvolution? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>内省に渡す、話したこと (prompts.ts の ReflectTalk)</summary>
public sealed record ReflectTalk
{
    public List<Dialogue> Dialogues { get; set; } = [];
    public List<ChatView> Chats { get; set; } = [];
    public Handoffs? Handoffs { get; set; }
    /// <summary>よそ者との会話で自分について言った文ごとの、一番近いノート (guard.ts の claimNotes)</summary>
    public Dictionary<string, ClaimNote>? ClaimNotes { get; set; }
    public List<Followup>? Followups { get; set; }
    public List<Stance> Stances { get; set; } = [];
    public Landing Landing { get; set; } = new();
    public Trail? Trail { get; set; }
    public List<CloseHint>? CloseHints { get; set; }
    public BlindNotes? Blind { get; set; }
    public List<BaselineView>? Baseline { get; set; }
    public BaselineTotals? BaselineTotals { get; set; }
    public List<Note>? ShallowNotes { get; set; }
    public Debts? Debts { get; set; }
    public List<CitationConflict>? Citations { get; set; }
    public List<SelfCited>? SelfCited { get; set; }
    public LastSelf? LastSelf { get; set; }
    public SelfEvolution? Evolution { get; set; }

    public bool Equals(ReflectTalk? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

// ---- 頭の答え。TS の型は確かめずに `as T` で受けているので、足りない項目は null で読む
//      (テストの偽の頭は一部の欄しか返さない)。足が unknown として確かめる欄で、TS の型自体が
//      unknown や合併型のものは JsonNode のまま持つ

public sealed record NewQuestion
{
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("theme")] public string? Theme { get; set; }
    [JsonPropertyName("track")] public string? Track { get; set; }
    [JsonPropertyName("interest")] public double? Interest { get; set; }
    [JsonPropertyName("importance")] public double? Importance { get; set; }
    [JsonPropertyName("feasibility")] public double? Feasibility { get; set; }

    public bool Equals(NewQuestion? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record BridgeIdeaDraft
{
    [JsonPropertyName("to_theme")] public string? ToTheme { get; set; }
    [JsonPropertyName("idea")] public string? Idea { get; set; }

    public bool Equals(BridgeIdeaDraft? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record SourceRead
{
    [JsonPropertyName("source")] public string? Source { get; set; }
    /// <summary>abstract / full / methods / none</summary>
    [JsonPropertyName("depth")] public string? Depth { get; set; }

    public bool Equals(SourceRead? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record CheckedItem
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    /// <summary>holds / overstated / wrong / unreadable</summary>
    [JsonPropertyName("result")] public string? Result { get; set; }
    [JsonPropertyName("note")] public string? Note { get; set; }

    public bool Equals(CheckedItem? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record BlockedItem
{
    [JsonPropertyName("target")] public string? Target { get; set; }
    [JsonPropertyName("reason")] public string? Reason { get; set; }
    [JsonPropertyName("needed")] public string? Needed { get; set; }

    public bool Equals(BlockedItem? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record ExploreAnswer
{
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("summary")] public string? Summary { get; set; }
    [JsonPropertyName("findings")] public string? Findings { get; set; }
    [JsonPropertyName("answered")] public bool? Answered { get; set; }
    /// <summary>yes / partial / none</summary>
    [JsonPropertyName("found")] public string? Found { get; set; }
    [JsonPropertyName("incomplete")] public bool? Incomplete { get; set; }
    [JsonPropertyName("searched")] public JsonNode? Searched { get; set; }
    [JsonPropertyName("sources_read")] public List<SourceRead>? SourcesRead { get; set; }
    [JsonPropertyName("checked")] public List<CheckedItem>? Checked { get; set; }
    [JsonPropertyName("also_answered")] public List<string>? AlsoAnswered { get; set; }
    [JsonPropertyName("new_questions")] public JsonNode? NewQuestions { get; set; }
    [JsonPropertyName("bridge_ideas")] public JsonNode? BridgeIdeas { get; set; }
    [JsonPropertyName("crawl")] public JsonNode? Crawl { get; set; }
    [JsonPropertyName("blocked")] public List<BlockedItem>? Blocked { get; set; }
    [JsonPropertyName("correction")] public string? Correction { get; set; }
    [JsonPropertyName("tiredness")] public JsonNode? Tiredness { get; set; }
    [JsonPropertyName("sleep_minutes")] public JsonNode? SleepMinutes { get; set; }

    public bool Equals(ExploreAnswer? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record SeedAnswer
{
    [JsonPropertyName("new_questions")] public JsonNode? NewQuestions { get; set; }
    [JsonPropertyName("crawl")] public JsonNode? Crawl { get; set; }
    [JsonPropertyName("tiredness")] public JsonNode? Tiredness { get; set; }
    [JsonPropertyName("sleep_minutes")] public JsonNode? SleepMinutes { get; set; }

    public bool Equals(SeedAnswer? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record ProposalDraft
{
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("why")] public string? Why { get; set; }
    [JsonPropertyName("idea")] public string? Idea { get; set; }

    public bool Equals(ProposalDraft? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record PostDraft
{
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("why")] public string? Why { get; set; }
    [JsonPropertyName("reply_to")] public string? ReplyTo { get; set; }

    public bool Equals(PostDraft? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record CloseByNote
{
    [JsonPropertyName("question_id")] public string? QuestionId { get; set; }
    [JsonPropertyName("note_id")] public string? NoteId { get; set; }

    public bool Equals(CloseByNote? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record ConflictSettled
{
    [JsonPropertyName("authors")] public string? Authors { get; set; }
    [JsonPropertyName("kind")] public string? Kind { get; set; }
    [JsonPropertyName("verdict")] public string? Verdict { get; set; }
    [JsonPropertyName("note_id")] public string? NoteId { get; set; }

    public bool Equals(ConflictSettled? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>
/// 内省の答え。足が unknown として確かめる欄 (merges・themes・walk_together・reestimate・
/// owner_corrections・self_changes・patterns・next_steps など) は JsonNode のまま持つ
/// </summary>
public sealed record ReflectAnswer
{
    [JsonPropertyName("diary")] public string? Diary { get; set; }
    [JsonPropertyName("self")] public JsonNode? Self { get; set; }
    /// <summary>文だけ (前の形) か { text, reply_at }</summary>
    [JsonPropertyName("owner_corrections")] public JsonNode? OwnerCorrections { get; set; }
    [JsonPropertyName("withdrawn_corrections")] public JsonNode? WithdrawnCorrections { get; set; }
    [JsonPropertyName("patterns")] public JsonNode? Patterns { get; set; }
    [JsonPropertyName("self_changes")] public JsonNode? SelfChanges { get; set; }
    [JsonPropertyName("next_steps")] public JsonNode? NextSteps { get; set; }
    [JsonPropertyName("bridge_ideas")] public JsonNode? BridgeIdeas { get; set; }
    [JsonPropertyName("proposals")] public List<ProposalDraft>? Proposals { get; set; }
    [JsonPropertyName("posts")] public List<PostDraft>? Posts { get; set; }
    [JsonPropertyName("merges")] public JsonNode? Merges { get; set; }
    [JsonPropertyName("close_by_note")] public List<CloseByNote>? CloseByNote { get; set; }
    [JsonPropertyName("walk_together")] public JsonNode? WalkTogether { get; set; }
    [JsonPropertyName("reestimate")] public JsonNode? Reestimate { get; set; }
    [JsonPropertyName("conflicts_settled")] public List<ConflictSettled>? ConflictsSettled { get; set; }
    [JsonPropertyName("themes")] public JsonNode? Themes { get; set; }

    public bool Equals(ReflectAnswer? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record ProfileAnswer
{
    [JsonPropertyName("owner")] public string? Owner { get; set; }
    [JsonPropertyName("new_questions")] public JsonNode? NewQuestions { get; set; }

    public bool Equals(ProfileAnswer? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record ChatAnswer
{
    [JsonPropertyName("reply")] public string? Reply { get; set; }
    [JsonPropertyName("stances")] public JsonNode? Stances { get; set; }
    [JsonPropertyName("unverified")] public JsonNode? Unverified { get; set; }
    [JsonPropertyName("delivered_corrections")] public JsonNode? DeliveredCorrections { get; set; }
    [JsonPropertyName("notes_used")] public JsonNode? NotesUsed { get; set; }
    /// <summary>{ text, kind } の配列 (語句だけの文字列でも来る。addPhrases が両方読む)</summary>
    [JsonPropertyName("flagged_phrases")] public JsonNode? FlaggedPhrases { get; set; }
    [JsonPropertyName("proposals")] public List<ProposalDraft>? Proposals { get; set; }
    [JsonPropertyName("new_questions")] public JsonNode? NewQuestions { get; set; }
    [JsonPropertyName("crawl")] public JsonNode? Crawl { get; set; }

    public bool Equals(ChatAnswer? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record XReplyDraft
{
    [JsonPropertyName("mention_id")] public string? MentionId { get; set; }
    [JsonPropertyName("reply")] public bool? Reply { get; set; }
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("why")] public string? Why { get; set; }
    [JsonPropertyName("unverified")] public JsonNode? Unverified { get; set; }

    public bool Equals(XReplyDraft? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record ConverseAnswer
{
    [JsonPropertyName("replies")] public List<XReplyDraft>? Replies { get; set; }
    [JsonPropertyName("new_questions")] public JsonNode? NewQuestions { get; set; }

    public bool Equals(ConverseAnswer? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

