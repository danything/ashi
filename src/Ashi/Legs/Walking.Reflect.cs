using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

public static partial class Walking
{
    /// <summary>内省 (step の終わり。順番が来たか、疲れていたら)</summary>
    private static async Task Reflect(
        WalkLegs legs, Config cfg, Core.Walk w, string today, Func<double> rng, Func<string> sys, Action<Usage> charge, Func<double> left,
        DateTimeOffset now, Func<string, Task> notify, CancellationToken ct)
    {
        var store = legs.Store;
        var head = legs.Head;
        // 内省の前に、よそ者と短く話す。話したことを内省の材料にして、自己記述まで届かせる
        // (内省のあとに話していたので、会話から残るのが問いだけだった。Ashi の指摘、2026-09-25)。
        // つまずいても歩み自体は失敗にしない (個性の種が 1 回減るだけ)
        if (legs.Stranger is not null && cfg.Stranger.Enabled)
        {
            // blindEvery 回に 1 回、自己記述を渡さずに話す (対照。既定は 0 で無し)
            var talks = cfg.Stranger.BlindEvery > 0 ? (store.Walk().StrangerTalks ?? 0) + 1 : 0;
            if (talks > 0) store.UpdateWalk(ww => ww with { StrangerTalks = talks });
            try
            {
                var talk = await Stranger.TalkWithStranger(new StrangerOptions
                {
                    Store = store,
                    Head = head,
                    Stranger = legs.Stranger,
                    Turns = cfg.Stranger.Turns,
                    Now = now,
                    Rng = rng,
                    Blind = talks > 0 && talks % cfg.Stranger.BlindEvery == 0,
                });
                charge(talk.Usage);
            }
            catch (Exception e)
            {
                if (e is HeadException he) charge(he.Usage);
                store.Log("stranger-failed", new JsonObject { ["error"] = e.Message });
            }
        }
        // 型の当たり率の基準線を測る (1 日 1 回)。つまずいても内省は続ける
        try
        {
            var b = await Baseline.MeasureBaseline(store, head, now, rng, ct);
            if (b is not null) charge(b.Usage);
        }
        catch (Exception e)
        {
            if (e is HeadException he) charge(he.Usage);
            store.Log("baseline-failed", new JsonObject { ["error"] = e.Message });
        }
        var selfBefore = store.Self();
        // ノートの著者の食い違い。続けて出たら確かめの問いを積む
        var conflicts = Citations.UnsettledConflicts(Citations.NoteCitationConflicts(store), store.Questions(), store.Walk().SettledConflicts);
        Citations.TrackConflicts(store, conflicts, now);
        // 持ち主に渡すものの台帳 (まだ渡していないもの・渡したもの・前回の内省の後に対話があったか) と、
        // よそ者との会話で自分について言った文に近いノート。どちらも足が並べるだけで、読むのは頭
        var dialogues = store.RecentDialogues(3);
        var handoffs = Guard.OwnerHandoffs(store.Walk().OwnerCorrections, store.RecentChats(30), w.LastSelf?.At);
        // 訂正がどの返事を指すかを引くための、持ち主への返事 (時刻と持ち主の言葉だけ使う)
        var ownerChats = store.RecentChats(ChatsForCorrections);
        // 前回の内省の後のノートが、元の問いとは別の開いた問いに答えていそうなもの。足は並べるだけ
        var hints = Guard.CloseHints(store.Notes(), store.Questions(), id => store.NoteBody(id), w.LastSelf?.At);

        ReflectX? x = null;
        if (store.XAccount() is not null && cfg.X.Enabled)
        {
            x = new ReflectX
            {
                // リンクだけの無関係な返信は材料にしない
                Conversations = Prompts.RecentConversationsText(store.Conversations()
                    .Select(c => ConversationView.Of(c with { Messages = c.Messages.Where(m => m.ByAshi || !X.LooksUnrelated(m.Text)).ToList() }))
                    .ToList()),
                CanPost = X.CanPost(store, cfg, now),
                CanReply = X.CanReply(store, cfg, now),
                Promises = UnreturnedPromises(store.Questions()),
                Returned = store.Questions()
                    .Where(q => q.Origin is not null && !string.IsNullOrEmpty(q.RepliedAt))
                    .OrderByDescending(q => q.RepliedAt ?? "", StringComparer.Ordinal)
                    .Take(5)
                    .ToList(),
            };
        }
        var pull = Guard.OwnerPull(store.Questions(), Guard.OwnerHandles(cfg));
        var shelf = new ReflectShelf
        {
            Questions = store.Questions(),
            Similar = [.. Guard.SimilarPairs(store.Questions())],
            Names = [.. Guard.NamePairs(store.Questions())],
            Pull = new ShelfPull { FromOwner = pull.FromOwner, Known = pull.Known, Total = pull.Total },
            Notes = Guard.LatestNoteByQuestion(store.Notes()),
        };
        var trail = Guard.WalkTrail(store.RecentLog(300), w.Intentions ?? []);
        var landing = Guard.StrangerLanding(store.Questions(), Guard.OwnerHandles(cfg));
        var blindNotes = Guard.BlindComparison(store.Notes(), store.Questions());
        var evolution = Guard.SelfEvolution(store.SelfHistory());
        // 相手の話のうち考えを動かしたものを、内省で ID で指させる
        var heard = Guard.HeardClaims(dialogues);
        var talkMaterial = new ReflectTalk
        {
            Dialogues = dialogues,
            Heard = heard,
            Contrast = Guard.CompareStrangers(store.RecentDialogues(100)),
            ClaimNotes = Guard.ClaimNotes(dialogues.SelectMany(d => d.AboutSelf ?? []).ToList(), store.Notes(), id => store.NoteBody(id)),
            SelfLines = Guard.SelfLines(dialogues.SelectMany(d => d.AboutSelf ?? []).ToList(), store.Self()),
            Handoffs = new Handoffs
            {
                Pending = handoffs.Pending,
                Delivered = handoffs.Delivered,
                Chats = handoffs.Chats,
                Groups = Guard.GroupCorrections(handoffs.Pending, ownerChats, store.Questions()),
                Later = Guard.CorrectionFollowups(handoffs.Pending, store.Notes(), id => store.NoteBody(id)),
                PushedOutNext = Guard.PushedOutNext(handoffs.Pending),
                Mode = cfg.OwnerCorrections,
            },
            CloseHints = Guard.ShownCloseHints(hints),
            Chats = store.RecentChats(5).Select(c => new ChatView { At = c.At, Question = c.Question, Reply = c.Reply }).ToList(),
            Followups = Guard.AdviceFollowups(store.RecentChats(30), store.Notes(), 2, w.LastSelf?.At),
            Stances = [.. (store.Walk().Stances ?? []).Take(10)],
            Landing = new Landing { Home = landing.Home, Own = landing.Own, Total = landing.Total, Verify = landing.Verify },
            Trail = new Trail
            {
                Steps = trail.Steps,
                Promised = trail.Promised,
                Kept = trail.Kept,
                Unmatched = trail.Unmatched,
                Missing = Guard.MissedPromises(
                    trail.Promised.Where(id => !trail.Kept.Contains(id)).ToList(),
                    store.Questions(),
                    Select.RestingThemes(w.RecentThemes, cfg),
                    trail.Steps,
                    hints),
            },
            Blind = new BlindNotes { Blind = blindNotes.Blind, Sighted = blindNotes.Sighted },
            Evolution = new SelfEvolution { First = evolution.First, Versions = evolution.Versions },
            LastSelf = w.LastSelf,
            SelfSize = Guard.MeasureSelf(store.Self()),
            SelfCited = Guard.SelfCitedFollowups(store.Self(), store.Notes(), id => store.NoteBody(id)),
            Baseline = Baseline.RecentBaselines(store.RecentLog(1000), 2),
            BaselineTotals = store.Walk().BaselineTotals ?? Baseline.BaselineTotalsFromLog(store.RecentLog(100_000)),
            Citations = conflicts,
            Debts = Guard.DebtLedger(store.Questions(), now, 14, store.Notes()),
            ShallowNotes = Js.Slice(store.Notes().Where(n => (n.Shallow ?? 0) > 0).ToList(), -10).AsEnumerable().Reverse().ToList(),
        };
        var (output, usage) = await head.ThinkJson(new ThinkRequest
        {
            Task = "reflect",
            System = sys(),
            Prompt = Prompts.ReflectPrompt(
                store.Notes(),
                store.Diary(today),
                [.. w.RecentThemes.Take(10)],
                w.Intentions ?? [],
                store.Proposals(),
                x,
                shelf,
                talkMaterial),
            Schema = Prompts.ReflectSchema,
            MaxCostUsd = left(),
        }, ct);
        charge(usage);
        var diary = Js.Str(Js.Get(output, "diary")) is { } d ? Js.Slice(Js.Trim(d), 0, 8000) : "";
        if (diary != "") store.AppendDiary(today, $"## {Time.LocalHm(now)}\n\n{diary}");
        var rawSelf = Js.Str(Js.Get(output, "self")) is { } rs ? Js.Trim(rs) : "";
        var self = Guard.AcceptSelf(JsonValue.Create(rawSelf));
        // 上限を超えたら、同じ内省の中で字数を示して 1 回だけ縮めさせる (黙って捨てて、直しがまるごと
        // 消えていた。次の内省で伝えるだけだと 1 回分遅れる。Ashi の改善案、2026-09-27)
        if (rawSelf.Length > Guard.SelfMax)
        {
            try
            {
                var shrunk = await head.ThinkJson(new ThinkRequest
                {
                    Task = "reflect-shrink",
                    System = sys(),
                    Prompt = Prompts.ShrinkSelfPrompt(rawSelf, Guard.SelfMax),
                    Schema = Prompts.ShrinkSelfSchema,
                }, ct);
                charge(shrunk.Usage);
                var again = Js.Str(Js.Get(shrunk.Output, "self")) is { } a ? Js.Trim(a) : "";
                store.Log("self-shrunk", new JsonObject { ["from"] = rawSelf.Length, ["to"] = again.Length });
                if (again != "")
                {
                    rawSelf = again;
                    self = Guard.AcceptSelf(JsonValue.Create(again));
                }
            }
            catch (Exception e)
            {
                if (e is HeadException he) charge(he.Usage);
            }
        }
        if (!string.IsNullOrEmpty(self)) store.SaveSelf(self, now);
        // 捨てたときは黙らない。記録し、次の内省で頭に伝える
        if (rawSelf != "" && string.IsNullOrEmpty(self))
            store.Log("self-rejected", new JsonObject { ["length"] = rawSelf.Length, ["max"] = Guard.SelfMax });
        // 内省で気づいた、持ち主に言ったことの訂正・持ち主に渡すことも台帳へ。渡した印の付いたものは、
        // いまの内省で一度見せたので落とす (足してから落とす。渡したばかりのことを積み直さないため)
        // 取り下げ (重なり・言い過ぎ) は足す前に外す (まとめ直した文が、元の文と近すぎて弾かれないように)。
        // 外したものと断ったものはログに残す
        // 台帳を読んでから書くまでを錠の中で (話す画面が同じ台帳に印を付けるので)
        lock (store.Gate)
        {
            var w3 = store.Walk();
            var taken = Guard.WithdrawCorrections(w3.OwnerCorrections, Js.Get(output, "withdrawn_corrections"));
            if (taken.Withdrawn.Count > 0 || taken.Refused.Count > 0)
            {
                var data = new JsonObject
                {
                    ["withdrawn"] = new JsonArray([.. taken.Withdrawn.Select(c => (JsonNode?)new JsonObject { ["id"] = c.Id, ["at"] = c.At, ["text"] = c.Text })]),
                };
                if (taken.Refused.Count > 0) data["refused"] = Js.JArr(taken.Refused);
                store.Log("corrections-withdrawn", data);
            }
            var ownerCorrections = Js.Get(output, "owner_corrections");
            if ((ownerCorrections is JsonArray oc && oc.Count > 0) || handoffs.Delivered.Count > 0 || taken.Withdrawn.Count > 0)
            {
                store.SaveWalk(w3 with
                {
                    OwnerCorrections = Guard.DropShownDelivered(
                        Guard.AddOwnerCorrections(taken.Ledger, ownerCorrections, now, null, null, chats: ownerChats),
                        handoffs.Delivered.Select(c => c.Id)),
                });
            }
        }
        var patterns = Guard.AcceptPatterns(Js.Get(output, "patterns"));
        if (patterns.Count > 0) store.UpdateWalk(ww => ww with { SelfPatterns = patterns });
        // 自己記述を何が動かしたか。頭の申告と、実際に変わったかを並べて残す。
        // 変わったのに申告が無ければ「申告なし」として数える (申告も頭の自己申告なので)
        var changes = Guard.AcceptSelfChanges(Js.Get(output, "self_changes"));
        var changed = !string.IsNullOrEmpty(self) && Js.Trim(self) != Js.Trim(selfBefore);
        if (changed || changes.Count > 0)
            store.Log("self-changed", new JsonObject
            {
                ["changed"] = changed,
                ["changes"] = new JsonArray([.. changes.Select(c => (JsonNode?)new JsonObject { ["what"] = c.What, ["trigger"] = c.Trigger, ["basis"] = c.Basis })]),
                ["undeclared"] = changed && changes.Count == 0,
            });
        store.UpdateWalk(ww => ww with
        {
            LastSelf = new LastSelf
            {
                At = Time.Iso(now),
                Result = rawSelf == "" ? "missing" : string.IsNullOrEmpty(self) ? "rejected" : changed ? "saved" : "unchanged",
                Length = rawSelf.Length,
                Declared = changes.Count,
                // 保存されなかった直しは中身ごと残し、次の内省で「未反映の直し」として並べる
                Unapplied = rawSelf != "" && string.IsNullOrEmpty(self) ? changes.Select(c => c.What).ToList() : null,
            },
        });
        var (proposals, proposed) = Guard.AcceptProposals(Js.Get(output, "proposals"), store.Proposals(), now);
        store.SaveProposals(proposals);
        // 頭が決めた統合とテーマの付け替えを、足が状態に当てる
        var merged = 0;
        var renamed = 0;
        var renames = new Dictionary<string, string>();
        List<QuestionNote> closedByNote = [];
        // 束ね直しただけのノート (incomplete) で閉じようとして、足が断ったもの
        List<QuestionNote> closeRefused = [];
        List<Reestimate> reestimated = [];
        List<QuestionNote> clued = [];
        // 考えを動かした相手の話。1 本だけ確かめの借りに積む
        var moved = Guard.MovedBy(Js.Get(output, "moved_by"), heard);
        Question? movedQuestion = null;
        store.UpdateQuestions(qs =>
        {
            var r = Guard.ApplyMerges(qs, Js.Get(output, "merges"), Js.Get(output, "themes"));
            merged = r.Merged;
            renamed = r.Renamed;
            renames = r.Renames;
            var c = Guard.CloseByNote(r.Questions, Js.Get(output, "close_by_note"), store.Notes(), now);
            closedByNote = c.Closed;
            closeRefused = c.Refused;
            // 見立ての付け直し (作ったときの値のまま、ずれて残っていた)
            var e = Guard.ApplyReestimates(c.Questions, Js.Get(output, "reestimate"));
            reestimated = e.Changed;
            // 答えまでは出ていないノートを、途中の手がかりとして問いに結ぶ (閉じた後に見るので、閉じた問いには付かない)
            var (withClues, linked) = Guard.LinkClues(e.Questions, Js.Get(output, "clues"), store.Notes());
            clued = linked;
            movedQuestion = Guard.MovedQuestion(moved, withClues, cfg, now);
            return movedQuestion is null ? withClues : Guard.TrimOpenQuestions([.. withClues, movedQuestion], cfg);
        });
        Guard.AddBridgeIdeas(store, Js.Get(output, "bridge_ideas"), null, now);
        // 著者の食い違いの決着 (別の論文だった・どちらかの誤りをノートで確かめた) は、それ以後一覧から外す
        var knownNotes = store.Notes().Select(n => n.Id).ToHashSet();
        var settled = new Dictionary<string, SettledConflict>(store.Walk().SettledConflicts ?? []);
        foreach (var s in Js.Arr(Js.Get(output, "conflicts_settled")))
        {
            var authors = Js.Str(Js.Get(s, "authors"));
            var kind = Js.Str(Js.Get(s, "kind"));
            var noteId = Js.JsString(Js.Get(s, "note_id"));
            if (authors is null || kind is not ("year" or "status") || !knownNotes.Contains(noteId)) continue;
            settled[Citations.ConflictKey(new CitationConflict { Authors = authors, Kind = kind, Variants = [] })] = new SettledConflict
            {
                Verdict = Js.String(Js.Get(s, "verdict")),
                NoteId = noteId,
                At = Time.Iso(now),
            };
        }
        // 次の一歩は内省のたびに書き直す (古い意図を引きずらない)
        // 付け替えたテーマは歩いた記録にも当てる。古い名前が残ると、同じテーマの歩みが 2 つの名前に
        // 割れて、休ませる判定 (themeWindowMax) がしばらく効かなかった (Ashi の指摘、2026-09-25)
        store.UpdateWalk(latest => latest with
        {
            RecentThemes = latest.RecentThemes.Select(t => renames.GetValueOrDefault(t) ?? t).ToList(),
            LastReflectStep = w.Steps,
            // 一緒に歩く組は内省のたびに書き直す
            WalkGroups = Guard.AcceptGroups(Js.Get(output, "walk_together"), store.Questions()),
            SettledConflicts = settled,
            Intentions = Guard.NormalizeIntentions(Guard.AcceptIntentions(Js.Get(output, "next_steps")), store.Notes(), store.Questions()),
        });
        // 次の一歩に書いた問いに印を付ける (続けて書かれたら、足が先に歩く)。上限で手放されていたら開き直す
        List<string> reopened = [];
        store.UpdateQuestions(qs =>
        {
            var ids = (store.Walk().Intentions ?? []).SelectMany(Guard.QuestionIds).ToHashSet();
            reopened = qs.Where(q => ids.Contains(q.Id) && Guard.Reopenable(q)).Select(q => q.Id).ToList();
            return Guard.MarkPromised(qs, store.Walk().Intentions ?? []);
        });
        // 外に出したいこと (新しい投稿 1 件と、約束への返信 1 件まで)。上限と長さは足が見る
        var posts = Js.Arr(Js.Get(output, "posts")).Where(p => Js.Str(Js.Get(p, "text")) is { } t && Js.Trim(t) != "").ToList();
        Question? Promise(JsonNode? id) =>
            Js.Str(id) is { } s && Js.Trim(s) != "" ? UnreturnedPromises(store.Questions()).FirstOrDefault(q => q.Id == Js.Trim(s)) : null;
        var post = posts.FirstOrDefault(p => Promise(Js.Get(p, "reply_to")) is null);
        var answer = posts.FirstOrDefault(p => Promise(Js.Get(p, "reply_to")) is not null);
        string? posted = null;
        string? replied = null;
        List<string> unposted = [];
        async Task<bool> Send(string text, Question? to)
        {
            if (X.XLength(text) > 280)
            {
                unposted.Add($"長すぎる({X.XLength(text)} / 280): {text}");
                return false;
            }
            return await TryPost(legs, text, now, to?.Origin is { } o ? new XReplyTo(o.ReplyId, o.ConversationId) : null, notify);
        }
        if (post is not null && X.CanPost(store, cfg, now))
        {
            var text = Js.Trim(Js.Str(Js.Get(post, "text"))!);
            if (await Send(text, null)) posted = text;
        }
        var toQ = answer is not null ? Promise(Js.Get(answer, "reply_to")) : null;
        if (answer is not null && toQ is not null && X.CanReply(store, cfg, now))
        {
            var text = Js.Trim(Js.Str(Js.Get(answer, "text"))!);
            if (await Send(text, toQ))
            {
                replied = text;
                MarkReplied(store, toQ.Id, now);
            }
        }
        var log = new JsonObject
        {
            ["selfUpdated"] = !string.IsNullOrEmpty(self),
            ["proposed"] = Js.JArr(proposed),
            ["merged"] = merged,
        };
        static JsonArray Pairs(IEnumerable<QuestionNote> xs) =>
            new([.. xs.Select(c => (JsonNode?)new JsonObject { ["id"] = c.Id, ["note"] = c.Note })]);
        static JsonArray Nums(IEnumerable<double> xs) => new([.. xs.Select(v => (JsonNode?)v)]);
        if (closedByNote.Count > 0) log["closedByNote"] = Pairs(closedByNote);
        if (clued.Count > 0) log["clues"] = Pairs(clued);
        if (moved.Count > 0)
            log["moved"] = new JsonArray([.. moved.Select(m => (JsonNode?)new JsonObject { ["at"] = m.In.At, ["claim"] = m.Claim })]);
        if (movedQuestion is not null) log["movedQuestion"] = movedQuestion.Id;
        if (closeRefused.Count > 0) log["closeRefused"] = Pairs(closeRefused);
        if (reestimated.Count > 0)
            log["reestimated"] = new JsonArray([.. reestimated.Select(e => (JsonNode?)new JsonObject
            {
                ["id"] = e.Id,
                ["from"] = Nums(e.From),
                ["to"] = Nums(e.To),
                ["why"] = e.Why,
            })]);
        log["renamed"] = renamed;
        if (posted is not null) log["posted"] = posted;
        if (replied is not null) log["replied"] = replied;
        if (reopened.Count > 0) log["reopened"] = Js.JArr(reopened);
        if (unposted.Count > 0) log["unposted"] = Js.JArr(unposted);
        log["usd"] = usage.CostUsd;
        store.Log("reflected", log);
    }
}
