using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>話しかけを断った (TS の ChatRefused)</summary>
public sealed class ChatRefusedException(string message) : Exception(message);

/// <summary>Chat.Talk に渡すもの (TS の ctx)</summary>
public sealed record ChatContext
{
    public required Store Store { get; init; }
    public required IHead Head { get; init; }
    public required IReadOnlyList<Tool> Tools { get; init; }
    public Func<DateTimeOffset>? Now { get; init; }
    public Func<string, Task>? Notify { get; init; }
}

public sealed record ChatResult(string Reply, List<string> Added, List<string> Crawl, double Usd);

/// <summary>いま頭が考えている発言</summary>
public sealed record ChatThinking(string Question, string At);

/// <summary>
/// 持ち主との対話。何を学んだかを聞く、調べ物を頼む。
/// 持ち主の発言は chat.jsonl に残り、持ち主の地図の材料になる (walk.ts の profile)。
/// 予算は歩みと同じ財布から出すが、1 日の上限に達していても話せる (1 通の上限は stepUsd)。
/// </summary>
public static partial class Chat
{
    private const int MaxTurns = 20;
    private const int MaxChars = 4000;
    /// <summary>質問で終わる返事の続きを数えるのに見る、前の返事の数</summary>
    private const int AskHistory = 2;

    /// <summary>何かを積んだと言う言い方</summary>
    [GeneratedRegex("(?:足します|足しておきます|足しました|記録します|記録しました|積みます|積んでおきます|追加します|追加しました|入れておきます|覚えておきます)")]
    private static partial Regex Unbacked();

    /// <summary>/\b[0-9a-f]{8}\b/g (\b は JS と同じく ASCII の語の境目)</summary>
    [GeneratedRegex(@"\b[0-9a-f]{8}\b", RegexOptions.ECMAScript)]
    private static partial Regex HexId();

    /// <summary>
    /// いま頭が考えている発言 (話しかけた人ごと)。返事を待つ間に画面を移って戻ると、送った発言が
    /// 保存前で見えず、消えたように見えた。画面はこれを見て「考えている」を出し、返事が来るまで待つ。
    /// 1 プロセスなので、ここに持てば足りる
    /// </summary>
    private static readonly ConcurrentDictionary<string, ChatThinking> Thinking = new();

    public static ChatThinking? ChatInFlight(string by) => Thinking.TryGetValue(by, out var t) ? t : null;

    public static async Task<ChatResult> Talk(ChatContext ctx, string by, IReadOnlyList<Turn> history, string message)
    {
        var store = ctx.Store;
        var head = ctx.Head;
        var now = ctx.Now?.Invoke() ?? Time.Now();
        var today = Time.LocalDay(now);
        var cfg = store.Config();
        var text = Js.Slice(Js.Trim(message), 0, MaxChars);
        if (text == "") throw new ChatRefusedException("何か書いてください");
        // 持ち主と話すのは、1 日の予算を使い切っていても止めない (持ち主の希望、2026-10-19)。1 通にかける
        // 上限だけは 1 歩と同じにする。使った分は同じ財布に積むので、その日の歩みはそのぶん早く止まる
        var left = cfg.Budget.StepUsd;

        var turns = history
            .Skip(Math.Max(0, history.Count - MaxTurns))
            .Where(t => (t.Role == "user" || t.Role == "assistant") && t.Text is not null && Js.Trim(t.Text) != "")
            .Select(t => new Turn(t.Role, Js.Slice(t.Text, 0, MaxChars)))
            .ToList();
        // 先頭は user でなければならない
        while (turns.Count > 0 && turns[0].Role == "assistant") turns.RemoveAt(0);

        Thinking[by] = new ChatThinking(text, Time.Iso(now));
        var phrases = Style.PhraseLedger(store).Select(p => p.Text).ToList();
        try
        {
            var prompt = Prompts.ChatPrompt(
                text,
                store.Notes(),
                store.Questions(),
                Feeds.FeedStatus(store, now),
                Blockers.BlockersText(store),
                News.NewsBlock(store.News().Items),
                Prompts.CorrectionsBlock(Guard.PendingCorrections(store.Walk().OwnerCorrections), cfg.OwnerCorrections),
                phrases);
            Task<ThinkResult<JsonNode>> Ask(string extra, IReadOnlyList<Tool> tools, double maxCostUsd) =>
                head.ThinkJson(new ThinkRequest
                {
                    Task = "chat",
                    System = Prompts.System(store.Core(), store.Self(), store.Owner()),
                    History = turns,
                    Prompt = $"{prompt}{extra}",
                    Schema = Prompts.ChatSchema,
                    Tools = tools,
                    MaxToolRounds = 4,
                    MaxCostUsd = maxCostUsd,
                });
            var first = await Ask("", ctx.Tools.Where(t => t.ReadOnly).ToList(), left);
            var output = first.Output;
            var usage = first.Usage;
            store.Charge(today, usage);
            // 返事が空なら、道具を外して一度だけ作り直させる。持ち主の「今調べて回答して」に空で 2 回返していた
            // (Ashi の改善案、2026-10-21)
            var empty = Js.Trim(Js.JsStringOr(output?["reply"], "")) == "";
            if (empty && left - usage.CostUsd > 0)
            {
                var again = await Ask(
                    "\n\n(前の答えは reply が空でした。道具はもう使えません。ここまでに分かったことと、分からなかったことで返事を書いてください)",
                    [],
                    left - usage.CostUsd);
                store.Charge(today, again.Usage);
                usage = Usage.Add(usage, again.Usage);
                output = again.Output;
                empty = Js.Trim(Js.JsStringOr(output?["reply"], "")) == "";
            }
            if (empty) store.Log("failed", new JsonObject { ["task"] = "chat", ["error"] = "返事が空だった" });
            Blockers.ResolveBlockers(store, "head:", now);
            List<string> added = [];
            store.UpdateQuestions(qs =>
            {
                var got = Guard.AcceptNewQuestions(RawQuestion.ListOf(output?["new_questions"]), qs, cfg, null, now, new QuestionFrom("chat"));
                // 返事の中で記憶だけで言ったことも、確かめる問いにして控える (頭の申告と、足が印から拾ったもの)
                var claims = Guard.MergeClaims(
                    Guard.AcceptClaims(output?["unverified"]),
                    Guard.MarkedClaims([Js.JsStringOr(output?["reply"], "")]));
                var bundles = Guard.BundleClaims(claims, [Js.JsStringOr(output?["reply"], "")]);
                var checks = Guard.AcceptNewQuestions(
                        Guard.ClaimQuestions(bundles.Select(b => b.Claim), "持ち主に"),
                        [.. qs, .. got],
                        cfg with { MaxNewQuestions = claims.Count },
                        null,
                        now,
                        new QuestionFrom("chat"))
                    .Select(q => Guard.WithSource(q, bundles) with { Verify = true })
                    .ToList();
                added = [.. got.Concat(checks).Select(q => q.Text)];
                return Guard.TrimOpenQuestions([.. qs, .. got, .. checks], cfg);
            });
            // 読みに行くのは次の歩みで (対話の返事は待たせない)。取った立場は内省で見せる
            var crawl = Walking.CrawlIds(output?["crawl"]);
            DeliveredResult told = null!;
            store.UpdateWalk(w =>
            {
                // 伝えたものは台帳から消さず、渡した印を付ける (次の内省で「渡した」と見せてから落とす)。
                // 返事が空なら、何も渡っていない
                told = Guard.MarkDelivered(w.OwnerCorrections, empty ? new JsonArray() : output?["delivered_corrections"], now);
                return w with
                {
                    CrawlRequests = [.. w.CrawlRequests.Concat(crawl).Distinct()],
                    Stances = Guard.AddStances(w.Stances, output?["stances"], now),
                    OwnerCorrections = told.Ledger,
                };
            });
            var reply = Js.Trim(Js.JsStringOr(output?["reply"], ""));
            if (reply == "") reply = "返事を作れなかった(頭が 2 回続けて空の返事を返した)。もう一度話しかけてください。";
            // 持ち主が指摘した言い回しは台帳に、頼まれた改善案は「直すこと」に積む
            var flagged = Style.AddPhrases(store, output?["flagged_phrases"], "owner", now);
            var (proposals, proposed) = Guard.AcceptProposals(output?["proposals"], store.Proposals(), now);
            if (proposed.Count > 0) store.SaveProposals(proposals);
            // 返す前に数え、当たったら中身を変えずに 1 回だけ書き直させる (持ち主の指摘、2026-10-09)
            var lint = Style.LintReply(reply, phrases, store.RecentChats(AskHistory).Select(c => c.Reply).ToList());
            // 「足します」と言ったのに、どの欄にも積んでいない。前は何も記録されないまま「足しました」と
            // 返していた (Ashi の改善案、2026-10-10)
            var unbacked = Unbacked().IsMatch(reply) && proposed.Count == 0 && flagged.Count == 0 && added.Count == 0;
            if (unbacked)
                lint.Add("「足します」「記録します」のように言っているが、改善案・言い回し・問いのどの欄にも何も積んでいない。足せていないなら、そう書く");
            var rewritten = false;
            string? draft = null;
            if (lint.Count > 0)
            {
                try
                {
                    var r = await head.ThinkJson(new ThinkRequest
                    {
                        Task = "chat-rewrite",
                        System = Prompts.System(store.Core(), store.Self(), store.Owner()),
                        Prompt = Prompts.ChatRewritePrompt(reply, lint),
                        Schema = Prompts.ChatRewriteSchema,
                        MaxCostUsd = Math.Max(0, left - usage.CostUsd),
                    });
                    store.Charge(today, r.Usage);
                    var again = Js.Trim(Js.JsStringOr(r.Output?["reply"], ""));
                    if (again != "")
                    {
                        draft = reply;
                        reply = again;
                        rewritten = true;
                    }
                }
                catch (HeadException e)
                {
                    // 書き直せなければ、最初の返事のまま返す (返事を止めない)
                    store.Charge(today, e.Usage);
                }
            }
            // 総称・全称・確度の語を含む文を残す (あとで、確かめて外れた率を印の有無で数える)
            var sweeping = Style.SweepingSentences([reply]);
            // 拠ったノート。あとで同じテーマのノートが増えたら、内省でこの返事を全文で見せる (Ashi の改善案、2026-10-06)
            var known = store.Notes().Select(n => n.Id).ToHashSet();
            var notes = Js.Arr(output?["notes_used"]).Select(Js.Str).Where(x => x is not null).Select(x => x!)
                .Concat(HexId().Matches(reply).Select(m => m.Value))
                .Distinct()
                .Where(known.Contains)
                .Take(10)
                .ToList();
            store.AppendChat(new ChatEntry
            {
                At = Time.Iso(now),
                By = by,
                Question = text,
                Reply = reply,
                Added = added,
                Notes = notes.Count > 0 ? notes : null,
                Lint = lint.Count > 0 ? lint : null,
                Rewritten = lint.Count > 0 ? rewritten : null,
                Draft = draft,
                Sweeping = sweeping.Count > 0 ? sweeping : null,
                Usd = usage.CostUsd,
            });
            var log = new JsonObject
            {
                ["by"] = by,
                ["added"] = Js.JArr(added),
                ["usd"] = usage.CostUsd,
            };
            if (lint.Count > 0)
            {
                log["lint"] = Js.JArr(lint);
                log["rewritten"] = rewritten;
            }
            if (flagged.Count > 0) log["flagged"] = Js.JArr(flagged);
            if (proposed.Count > 0) log["proposed"] = Js.JArr(proposed);
            if (told.Delivered.Count > 0) log["delivered"] = Js.JArr(told.Delivered);
            store.Log("chat", log);
            return new ChatResult(reply, added, crawl, usage.CostUsd);
        }
        catch (Exception e)
        {
            if (e is HeadException he) store.Charge(today, he.Usage);
            if (e is HeadAccessException ha)
                await Blockers.RaiseBlocker(store, "head", ha.Blockage, now, ctx.Notify ?? Blockers.WebhookNotify);
            throw;
        }
        finally
        {
            Thinking.TryRemove(by, out _);
        }
    }
}
