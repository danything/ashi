using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Web.Ui;

public sealed record ErrorModel(Chrome Chrome, int Status, string Message);

public sealed record LoginModel(Chrome Chrome, string To, bool Configured);

public sealed record HomeCounts(int Open, int Owner, int Self, int Answered, int Notes);

public sealed record ScoredQuestion(Question Q, double Score, string? BridgedFrom = null);

public sealed record HomeModel(
    Chrome Chrome, JsonObject? Form, Walk Walk, bool Walking, bool Paused, Budget Budget, Config Cfg,
    HomeCounts Counts, List<ScoredQuestion> Next, List<Note> Notes, List<LogEntry> Log);

public sealed record ChatPast(string At, string Question, string Reply, string Html, List<string> Added);

public sealed record ChatModel(Chrome Chrome, List<ChatPast> Past, ChatThinking? Pending, (int Count, string? Oldest) Unsaid);

public sealed record NoteRow(Note N, string Track);

public sealed record NotesModel(Chrome Chrome, List<NoteRow> Notes, string Q, DiaryView Diary);

public sealed record NoteModel(Chrome Chrome, Note Note, Question? Question, string Html);

public sealed record QuestionsModel(
    Chrome Chrome, JsonObject? Form, List<ScoredQuestion> Open, (int FromOwner, int Known, int Total) Pull,
    (int Home, int Own, int Total, int Verify) Landing, List<ScoredQuestion> Parked, List<ScoredQuestion> Closed);

public sealed record MapModel(Chrome Chrome, ThoughtMap Map);

public sealed record ContextCounts(int Questions, int Notes, int Steps);

public sealed record ContextModel(
    Chrome Chrome, JsonObject? Form, string Core, bool CoreOk, string Self, string System, string Config,
    List<string> Intentions, List<OwnerCorrection> Corrections, List<BridgeIdea> Bridges, StrangerConfig Stranger,
    List<Dialogue> Dialogues, bool Stepping, OwnerView Owner, ContextCounts Counts);

public sealed record ProposalRow(Proposal P, string WhyHtml, string IdeaHtml, string NewIssueUrl);

public sealed record ProposalsModel(Chrome Chrome, JsonObject? Form, List<ProposalRow> Open, List<ProposalRow> Done, BlockedView Blocked);

public sealed record SettingsToday(int Steps, long InputTokens, long OutputTokens);

public sealed record SettingsModel(
    Chrome Chrome, JsonObject? Form, Config Cfg, string Json, List<string> Models, string[] FeedKinds,
    List<(string Name, bool Ok)> Secrets, List<string> LegacyEnv, SettingsToday Today, List<Budget> History,
    List<PhraseEntry> Phrases, List<Style.OpeningAndClosing> Edges, List<Style.StyleGroup> Style);

public sealed record XAccountView(string Username, string ConnectedAt, string? LastMentionsAt);

public sealed record XToday(double Usd, int Posts, int Replies);

public sealed record XCleanupView(int Total, int Deleted, int Left, int Failed, string? LastRunAt, string? LastError, string? DoneAt);

public sealed record XMessageView(XMessage M, bool Unrelated);

public sealed record XConversationView(XConversation C, List<XMessageView> Messages);

public sealed record XModel(
    Chrome Chrome, JsonObject? Form, bool Configured, bool Enabled, XAccountView? Account, XConfig Limits, XToday Today,
    double WriteUsd, XCleanupView? Cleanup, List<XConversationView> Conversations);

/// <summary>束ねた画面の面に、その面のフォームの結果 (form) を添えて渡す</summary>
public sealed record PaneModel<T>(T Data, JsonObject? Form);
