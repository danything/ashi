import type { Config } from "../config.ts";
import {
  type Budget,
  localStamp,
  newId,
  type Note,
  type Proposal,
  type Question,
  type Store,
} from "../state.ts";
import { byRank, score, VERIFY_THEME, walkedCount } from "./select.ts";

/**
 * ガードレール。頭が何を言っても、ここを通したものだけが状態に残る。
 * 頭の判断よりこちらが常に勝つ。
 */

/** 頭の数値の見立てを 0〜1 に。数でなければ真ん中 */
export const unit = (v: unknown): number =>
  typeof v === "number" && Number.isFinite(v)
    ? Math.min(1, Math.max(0, v))
    : 0.5;

/** 休む時間(分)を設定の範囲に丸める。頭が何も言わなければ下限 */
export function clampSleep(
  minutes: unknown,
  cfg: Pick<Config, "sleep">,
): number {
  const m =
    typeof minutes === "number" && Number.isFinite(minutes)
      ? minutes
      : cfg.sleep.minMinutes;
  return Math.min(
    cfg.sleep.maxMinutes,
    Math.max(cfg.sleep.minMinutes, Math.round(m)),
  );
}

/** テーマは短い名前に揃える(表記ゆれで連続の制限をすり抜けないよう、空白と大文字小文字を畳む) */
export function normalizeTheme(t: unknown): string {
  const s =
    typeof t === "string"
      ? t.normalize("NFKC").trim().replace(/\s+/g, " ").toLowerCase()
      : "";
  return s.slice(0, 40) || "その他";
}

const normalizeText = (t: string) =>
  t.normalize("NFKC").replace(/\s+/g, "").toLowerCase();

export interface RawQuestion {
  text?: unknown;
  theme?: unknown;
  interest?: unknown;
  importance?: unknown;
  feasibility?: unknown;
  track?: unknown;
}

/** 日本語の短い文の近さ。文字 bigram の Jaccard 係数(記号と空白は除く) */
export function bigrams(text: string): Set<string> {
  const t = text
    .normalize("NFKC")
    .replace(/[\s\p{P}\p{S}]/gu, "")
    .toLowerCase();
  const out = new Set<string>();
  for (let i = 0; i < t.length - 1; i++) out.add(t.slice(i, i + 2));
  return out;
}

export function jaccard(a: Set<string>, b: Set<string>): number {
  let n = 0;
  for (const x of a) if (b.has(x)) n++;
  return n / (a.size + b.size - n || 1);
}

/**
 * これ以上近ければ、ほぼ同じ問いとして受け取らない。2026-09-25 の実際の問い(45 本)で測ると、
 * 言い換えの重複は 0.25〜0.49、話題は同じでも別の問い(定義か効果か)が 0.33〜0.41 と重なっていた。
 * 足がはじくのは明らかなものだけにして、その下は内省で頭に統合の候補として見せる(similarPairs)
 */
export const NEAR_DUPLICATE = 0.45;
export const SIMILAR = 0.25;

export interface QuestionFrom {
  source: NonNullable<Question["source"]>;
  via?: string;
}

/**
 * 頭が出した新しい問いのうち、形が正しく、重複しないものを上限まで。
 * - 文字がほぼ同じ問い(NEAR_DUPLICATE 以上)は受け取らず、既存の問いの echoes を足す。
 *   比べる相手は開いた問いだけでなく、統合で手放した問い(統合先の echoes を足す)・答えた問い・
 *   未測定の棚の問いも(言い換えるだけで、内省でまとめた分や閉じた問いが開き直っていた。Ashi の指摘、2026-09-25)。
 *   点数の低さで手放しただけの問い(mergedInto の無い dropped)は比べない。また出てきたなら、もう一度歩く価値がある
 * - テーマの開いた問いが maxOpenPerTheme に達していたら受け取らない。見たことのないテーマ名でも、
 *   近い(SIMILAR 以上の)開いた問いがあれば、そのテーマの問いとして数えて名前も揃える(新しい名前で上限を抜けていた)
 */
export function acceptNewQuestions(
  raw: RawQuestion[] | undefined,
  existing: Question[],
  cfg: Pick<Config, "maxNewQuestions"> &
    Partial<Pick<Config, "maxOpenPerTheme">>,
  parentId: string | undefined,
  now: Date,
  from?: QuestionFrom,
): Question[] {
  const seen = new Set(existing.map((q) => normalizeText(q.text)));
  const byId = new Map(existing.map((q) => [q.id, q]));
  const open = existing.filter((q) => q.status === "open");
  const grams = open.map((q) => ({ q, g: bigrams(q.text) }));
  const closed = existing
    .filter(
      (q) =>
        q.status === "answered" ||
        q.status === "parked" ||
        (q.status === "dropped" && q.mergedInto),
    )
    .map((q) => ({ q, g: bigrams(q.text) }));
  const perTheme = new Map<string, number>();
  for (const q of open) perTheme.set(q.theme, (perTheme.get(q.theme) ?? 0) + 1);
  const out: Question[] = [];
  for (const r of raw ?? []) {
    if (out.length >= cfg.maxNewQuestions) break;
    if (typeof r?.text !== "string") continue;
    const text = r.text.trim().slice(0, 300);
    const key = normalizeText(text);
    if (!key || seen.has(key)) continue;
    const g = bigrams(text);
    const twin =
      grams.find((x) => jaccard(g, x.g) >= NEAR_DUPLICATE) ??
      closed.find((x) => jaccard(g, x.g) >= NEAR_DUPLICATE);
    if (twin) {
      // 同じ問いがまた出た。受け取らず、数だけ足す。統合で手放した問いなら統合先に
      const into = mergedTarget(twin.q, byId);
      into.echoes = (into.echoes ?? 0) + 1;
      continue;
    }
    let theme = normalizeTheme(r.theme);
    if (!perTheme.has(theme)) {
      const near = grams
        .map((x) => ({ x, v: jaccard(g, x.g) }))
        .filter((o) => o.v >= SIMILAR && o.x.q.status === "open")
        .sort((a, b) => b.v - a.v)[0];
      if (near) theme = near.x.q.theme;
    }
    if (
      cfg.maxOpenPerTheme &&
      (perTheme.get(theme) ?? 0) >= cfg.maxOpenPerTheme
    )
      continue;
    seen.add(key);
    perTheme.set(theme, (perTheme.get(theme) ?? 0) + 1);
    const q: Question = {
      id: newId(),
      text,
      theme,
      track: r.track === "owner" ? "owner" : "self",
      interest: unit(r.interest),
      importance: unit(r.importance),
      feasibility: unit(r.feasibility),
      status: "open",
      visits: 0,
      createdAt: now.toISOString(),
      parentId,
      ...(from
        ? { source: from.source, ...(from.via ? { via: from.via } : {}) }
        : {}),
    };
    grams.push({ q, g });
    out.push(q);
  }
  return out;
}

/** 統合で手放した問いの行き先をたどる(統合先がさらに統合されていることがある) */
function mergedTarget(q: Question, byId: Map<string, Question>): Question {
  let cur = q;
  const visited = new Set<string>();
  while (cur.mergedInto && !visited.has(cur.id)) {
    visited.add(cur.id);
    const next = byId.get(cur.mergedInto);
    if (!next) break;
    cur = next;
  }
  return cur;
}

/** 近い問いの組(統合の候補)。同じ系統の開いた問いで、SIMILAR 以上 NEAR_DUPLICATE 未満。近い順 */
export function similarPairs(
  qs: Question[],
  limit = 12,
): [Question, Question, number][] {
  const open = qs
    .filter((q) => q.status === "open")
    .map((q) => ({ q, g: bigrams(q.text) }));
  const pairs: [Question, Question, number][] = [];
  for (let i = 0; i < open.length; i++) {
    for (let j = i + 1; j < open.length; j++) {
      const a = open[i];
      const b = open[j];
      if (!a || !b || a.q.track !== b.q.track) continue;
      const v = jaccard(a.g, b.g);
      if (v >= SIMILAR) pairs.push([a.q, b.q, v]);
    }
  }
  return pairs.sort((x, y) => y[2] - x[2]).slice(0, limit);
}

/** 固有名として数えない、大文字で始まる一般語 */
const NOT_NAMES = new Set([
  "The",
  "This",
  "That",
  "And",
  "For",
  "With",
  "From",
  "Not",
  "Journal",
  "Research",
  "Review",
  "Science",
  "Nature",
  "University",
  "Press",
  "Proceedings",
  "GitHub",
  "OpenAlex",
  "Europe",
  "PMC",
]);

/**
 * 問いの文から固有名らしい語を拾う: 大文字で始まる 3 字以上のローマ字の語(人名・論文名・地名)と、
 * 『』「」で括った 3 字以上の題。一般語(NOT_NAMES)は外す
 */
export function properNames(text: string): Set<string> {
  const out = new Set<string>();
  for (const m of text.matchAll(/\b[A-Z][A-Za-zÀ-ɏ'-]{2,}\b/g))
    if (!NOT_NAMES.has(m[0]) && m[0] !== m[0].toUpperCase()) out.add(m[0]);
  for (const m of text.matchAll(/[『「]([^』」]{3,40})[』」]/g))
    if (m[1]) out.add(m[1]);
  return out;
}

/**
 * 開いた確かめの問い(借り)と、同じ固有名を含むほかの開いた問いの組。文字の近さ(similarPairs)では
 * 拾えない、同じ人物・同じ出来事を聞く組を、内省で walk_together や merges の候補として見せる。足は
 * 名前の一致を見るだけで、組にするかは頭が決める。数学の会話から Scholze についての借りが 2 本でき
 * たが、同じことを聞く 51b7e365 が前から開いていた。内省で自分で気づいて組にした(5affddd8、Ashi の
 * 改善案、2026-11-21)。文字の近い組(SIMILAR 以上)は similarPairs に出るので除く
 */
export function namePairs(
  qs: Question[],
  limit = 8,
): [Question, Question, string][] {
  const open = qs
    .filter((q) => q.status === "open")
    .map((q) => ({ q, names: properNames(q.text), g: bigrams(q.text) }));
  const pairs: [Question, Question, string][] = [];
  for (const a of open) {
    if (!a.q.verify || !a.names.size) continue;
    for (const b of open) {
      if (b.q.id === a.q.id) continue;
      // 確かめどうしの組は 1 度だけ
      if (b.q.verify && b.q.id < a.q.id) continue;
      const shared = [...a.names].find((n) => b.names.has(n));
      if (!shared) continue;
      if (jaccard(a.g, b.g) >= SIMILAR) continue;
      pairs.push([a.q, b.q, shared]);
    }
  }
  return pairs.slice(0, limit);
}

export interface MergeDraft {
  keep?: unknown;
  drop?: unknown;
  theme?: unknown;
}

export interface ThemeRenameDraft {
  from?: unknown;
  to?: unknown;
}

/**
 * 内省で頭が決めた統合を、足が状態に当てる。keep と drop は開いた問いの ID でなければ無視する。
 * drop は手放し(mergedInto に keep)、keep のテーマを揃える。themes はテーマの名前をまとめて付け替える
 */
export function applyMerges(
  qs: Question[],
  merges: unknown,
  themes: unknown,
): {
  questions: Question[];
  merged: number;
  renamed: number;
  /** テーマの付け替え(古い名前 → 新しい名前)。歩いたテーマの記録(recentThemes)にも当てる */
  renames: Map<string, string>;
} {
  const byId = new Map(qs.map((q) => [q.id, { ...q }]));
  const renames = new Map<string, string>();
  let merged = 0;
  let renamed = 0;
  for (const m of (Array.isArray(merges) ? merges : []).slice(
    0,
    10,
  ) as MergeDraft[]) {
    const keep = typeof m?.keep === "string" ? byId.get(m.keep) : undefined;
    if (!keep) continue;
    if (keep.status !== "open") continue;
    for (const id of (Array.isArray(m.drop) ? m.drop : []).slice(0, 20)) {
      const d = typeof id === "string" ? byId.get(id) : undefined;
      if (!d || d.id === keep.id || d.status !== "open") continue;
      d.status = "dropped";
      d.mergedInto = keep.id;
      keep.echoes = (keep.echoes ?? 0) + 1 + (d.echoes ?? 0);
      merged++;
    }
    if (typeof m.theme === "string" && m.theme.trim())
      keep.theme = normalizeTheme(m.theme);
  }
  for (const t of (Array.isArray(themes) ? themes : []).slice(
    0,
    10,
  ) as ThemeRenameDraft[]) {
    if (typeof t?.to !== "string" || !t.to.trim() || !Array.isArray(t.from))
      continue;
    const to = normalizeTheme(t.to);
    const from = new Set(
      t.from
        .filter((x): x is string => typeof x === "string")
        .map(normalizeTheme),
    );
    for (const f of from) if (f !== to) renames.set(f, to);
    for (const q of byId.values()) {
      if (q.status === "open" && from.has(q.theme) && q.theme !== to) {
        q.theme = to;
        renamed++;
      }
    }
  }
  return {
    questions: qs.map((q) => byId.get(q.id) ?? q),
    merged,
    renamed,
    renames,
  };
}

/**
 * 個性(self)の開いた問いのうち、持ち主から生まれたものの割合。LLM を使わない機械的な数字。
 * 親をたどり、途中に先回り(owner)の問いがあるか、根が持ち主の地図・持ち主との対話・X での持ち主との
 * 会話なら「持ち主から」。親を 1 代しか見ておらず、孫の世代で増えた群を数え落としていた(Ashi の指摘、2026-09-25)。
 * 根が問い探し(seed)のものは「分からない」に数える。問い探しでも頭は持ち主の地図を丸ごと見ているので、
 * 持ち主と無関係とは言えない。出どころの記録が無いものも「分からない」
 */
export function ownerPull(
  qs: Question[],
  ownerHandles: string[],
): { fromOwner: number; known: number; total: number } {
  const byId = new Map(qs.map((q) => [q.id, q]));
  const handles = new Set(ownerHandles.map((h) => h.toLowerCase()));
  const self = qs.filter((q) => q.status === "open" && q.track === "self");
  let fromOwner = 0;
  let known = 0;
  for (const q of self) {
    const r = lineage(q, byId, handles);
    if (r === "unknown") continue;
    known++;
    if (r === "owner") fromOwner++;
  }
  return { fromOwner, known, total: self.length };
}

/**
 * よそ者から来た問いが、どこに着地したか。
 * - home: 持ち主由来のテーマ(先回りの問いか、親をたどると持ち主に行き着く問いがあるテーマ)。
 *   出どころだけ見て「外」と数えると、頭が相手の話を持ち主の関心へ引き戻していても見えない
 *   (Ashi の指摘、2026-09-25)
 * - own: 持ち主由来ではないが、その問いより前からあった自分(self)のテーマ。持ち主ではなく
 *   自分の型に引き戻している(鉄道の話し相手から出た問いが 2 本とも前からのテーマに入った。
 *   Ashi の改善案、2026-09-26)
 * - 残り(total - home - own)が、よそ者が本当に新しく持ち込んだテーマ
 * テーマは受け取るときに近い問いのテーマへ揃えるので(acceptNewQuestions)、引き戻されたものは既存のテーマに入る
 *
 * 確かめの借り(verify)は着地に数えず、本数だけ別に返す(verify)。借りは足がテーマ「確かめること」に
 * 入れるので、頭がどこへ着地させたかの物差しにならない。持ち主への借りが同じテーマにあるあいだは
 * 全部 home に入り、新しいテーマには決してならなかった(278 本のうち 114 本が借り。Ashi の改善案、
 * 2026-11-10)
 */
export function strangerLanding(
  qs: Question[],
  ownerHandles: string[],
): { home: number; own: number; total: number; verify: number } {
  const byId = new Map(qs.map((q) => [q.id, q]));
  const handles = new Set(ownerHandles.map((h) => h.toLowerCase()));
  const rooted = new Set(
    qs
      .filter(
        (q) =>
          q.source !== "stranger" &&
          !q.mergedInto &&
          (q.track === "owner" || lineage(q, byId, handles) === "owner"),
      )
      .map((q) => q.theme),
  );
  /** テーマごとに、よそ者以外の self の問いがいちばん早く現れた時刻 */
  const selfSince = new Map<string, string>();
  for (const q of qs) {
    if (q.source === "stranger" || q.track !== "self" || q.mergedInto) continue;
    const had = selfSince.get(q.theme);
    if (!had || q.createdAt < had) selfSince.set(q.theme, q.createdAt);
  }
  const all = qs.filter((q) => q.source === "stranger" && !q.mergedInto);
  const s = all.filter((q) => !q.verify);
  let home = 0;
  let own = 0;
  for (const q of s) {
    if (rooted.has(q.theme)) home++;
    else {
      const since = selfSince.get(q.theme);
      if (since && since < q.createdAt) own++;
    }
  }
  return { home, own, total: s.length, verify: all.length - s.length };
}

/** 自己記述を渡さずに歩いた個性のノートと、渡して歩いた個性のノートを数件ずつ(新しい順) */
export function blindComparison(
  notes: Note[],
  qs: Question[],
  n = 4,
): { blind: Note[]; sighted: Note[] } {
  const track = new Map(qs.map((q) => [q.id, q.track]));
  const self = notes.filter((x) => track.get(x.questionId) === "self");
  return {
    blind: self
      .filter((x) => x.blind)
      .slice(-n)
      .reverse(),
    sighted: self
      .filter((x) => !x.blind)
      .slice(-n)
      .reverse(),
  };
}

/** ぼかし(手探り)の言い方と、言い切りの言い方。まずは単純な語のリスト(Ashi の案。良い基準は分かっていない) */
const HEDGES = [
  "らしい",
  "と思う",
  "かもしれない",
  "たぶん",
  "おそらく",
  "ようだ",
  "ように見える",
  "だろう",
  "気がする",
  "はず",
  "のではないか",
  "可能性",
];
const ASSERTS = [
  "必ず",
  "決して",
  "明らかに",
  "違いない",
  "間違いなく",
  "確かに",
  "常に",
];

const countWords = (text: string, words: string[]) =>
  words.reduce((n, w) => n + text.split(w).length - 1, 0);

/**
 * 自己記述の 1 版のぼかしと言い切りの数。LLM は書き直すたびにぼかしを削って言い切りへ寄ると
 * 報告されている(伝言ゲームの研究)ので、版ごとに並べて内省に見せる(Ashi の改善案、2026-09-26)
 */
export function hedgeStats(text: string): {
  sentences: number;
  hedges: number;
  asserts: number;
} {
  const sentences = text
    .split(/[。!?\n]/)
    .filter((x) => x.trim().length > 4).length;
  return {
    sentences,
    hedges: countWords(text, HEDGES),
    asserts: countWords(text, ASSERTS),
  };
}

/** 自己記述の版から、最初の版と、直近 12 版のぼかし・言い切りの数(古い順) */
export function selfEvolution(history: { at: string; text: string }[]): {
  first?: { at: string; text: string };
  versions: {
    at: string;
    sentences: number;
    hedges: number;
    asserts: number;
  }[];
} {
  return {
    first: history[0],
    versions: history
      .slice(-12)
      .map((v) => ({ at: v.at, ...hedgeStats(v.text) })),
  };
}

/** 内省で頭が挙げた、自分の型の言葉や短い句。8 個まで、1 個 40 字まで */
export function acceptPatterns(v: unknown): string[] {
  if (!Array.isArray(v)) return [];
  return [
    ...new Set(
      v
        .filter((x): x is string => typeof x === "string" && x.trim() !== "")
        .map((x) => x.trim().slice(0, 40)),
    ),
  ].slice(0, 8);
}

/**
 * よそ者との会話で、自分の型の言葉が Ashi の最初の返事に出たか、相手がそれより先に言ったか。
 * 語の一致だけの粗い目安(Ashi の案)
 */
export function patternHits(
  turns: { by: "stranger" | "ashi"; text: string }[],
  patterns: string[],
): { word: string; firstReply: boolean; strangerFirst: boolean }[] {
  const first = turns.findIndex((t) => t.by === "ashi");
  if (first < 0) return [];
  const before = turns
    .slice(0, first)
    .filter((t) => t.by === "stranger")
    .map((t) => t.text)
    .join("\n");
  const reply = turns[first]?.text ?? "";
  return patterns
    .map((word) => ({
      word,
      firstReply: reply.includes(word),
      strangerFirst: before.includes(word),
    }))
    .filter((p) => p.firstReply);
}

/**
 * よそ者との会話の Ashi の返事ごとに、自分の型の言葉が何回出たか。出なかった返事は入れない。
 * 最初の返事しか見ておらず、3 つ目の返事に型を 2 つ並べても見えなかった(Ashi の改善案、2026-10-26)。
 * 文字の一致だけなので、言い換えた型は拾えない
 */
export function patternsByReply(
  turns: { by: "stranger" | "ashi"; text: string }[],
  patterns: string[],
): { reply: number; hits: { word: string; count: number }[] }[] {
  const words = [...new Set(patterns.filter((w) => w.trim() !== ""))];
  return turns
    .filter((t) => t.by === "ashi")
    .map((t, i) => ({
      reply: i + 1,
      hits: words
        .map((word) => ({ word, count: t.text.split(word).length - 1 }))
        .filter((h) => h.count > 0),
    }))
    .filter((r) => r.hits.length > 0);
}

/** 文の中の問い ID(8 桁の 16 進) */
export const questionIds = (s: string): string[] =>
  s.match(/\b[0-9a-f]{8}\b/g) ?? [];

/**
 * 次の一歩の中の 8 桁の ID を確かめる。ノートの ID なら元の問いの ID に置き換え、どちらでもなければ
 * その場で印を付ける(ノートの ID を書いて「一覧に無い」で照合できなかった。Ashi の改善案、2026-09-27)
 */
export function normalizeIntentions(
  intentions: string[],
  notes: { id: string; questionId: string }[],
  qs: { id: string }[],
): string[] {
  const questionIds = new Set(qs.map((q) => q.id));
  const noteQuestion = new Map(notes.map((n) => [n.id, n.questionId]));
  return intentions.map((text) => {
    const unknown: string[] = [];
    const fixed = text.replace(/\b[0-9a-f]{8}\b/g, (id) => {
      if (questionIds.has(id)) return id;
      const qid = noteQuestion.get(id);
      // ノートの ID は残さない(残すと照合でまた「一覧に無い」と数える)
      if (qid) return `${qid}(ノートの ID を、その問いの ID に置き換えた)`;
      unknown.push(id);
      return id;
    });
    return unknown.length
      ? `${fixed} ※${unknown.join("・")} は問いの ID ではないので、足は照合できない`
      : fixed;
  });
}

/**
 * 内省の次の一歩に書かれた問いに、続けて書かれた回数を付ける。書かれなくなったら消す
 */
/**
 * 内省の close_by_note を当てる。開いた問いを、答えの出たノートで閉じる(answeredBy にノートの ID)。
 * merges は開いた問いどうしにしか使えず、閉じた問いと同じことを聞く問いが開いたまま残っていた
 * (Ashi の改善案、2026-10-10)。ノートが無い・問いが開いていないものは当てない。1 回 10 件まで
 *
 * 新しく確かめられず束ね直しただけのノート(Note.incomplete)は答えにしない。断ったものは refused に
 * 返す(黙って捨てない)
 */
export function closeByNote(
  qs: Question[],
  raw: unknown,
  notes: { id: string; incomplete?: boolean }[],
  now: Date,
): {
  questions: Question[];
  closed: { id: string; note: string }[];
  refused: { id: string; note: string }[];
} {
  const known = new Set(notes.filter((n) => !n.incomplete).map((n) => n.id));
  const unfinished = new Set(
    notes.filter((n) => n.incomplete).map((n) => n.id),
  );
  const want = new Map<string, string>();
  const refused: { id: string; note: string }[] = [];
  for (const x of (Array.isArray(raw) ? raw : []).slice(0, 10)) {
    const q = typeof x?.question_id === "string" ? x.question_id.trim() : "";
    const n = typeof x?.note_id === "string" ? x.note_id.trim() : "";
    if (q && known.has(n)) want.set(q, n);
    else if (q && unfinished.has(n)) refused.push({ id: q, note: n });
  }
  const closed: { id: string; note: string }[] = [];
  const questions = qs.map((q) => {
    const note = want.get(q.id);
    if (!note || q.status !== "open") return q;
    closed.push({ id: q.id, note });
    const { promised: _, ...rest } = q;
    return {
      ...rest,
      status: "answered" as const,
      answeredBy: note,
      lastVisitedAt: now.toISOString(),
    };
  });
  return { questions, closed, refused };
}

/**
 * 外に残っている借り(外で確かめずに言ったことの確かめの問い)の台帳。開いているものと、最近閉じた
 * もの。自己記述に一覧を書いていて 4000 字の 1 割以上を取り、消すと照合もできなくなっていた
 * (Ashi の改善案、2026-10-10)。足が状態から出すので、自己記述に書かなくてよい
 */
export function debtLedger(
  qs: Question[],
  now: Date,
  days = 14,
  notes: Note[] = [],
): {
  open: Question[];
  closed: Question[];
  notes: Record<string, { id: string; title: string }>;
} {
  const since = now.getTime() - days * 86400e3;
  const debts = qs.filter((q) => q.verify);
  return {
    open: debts
      .filter((q) => q.status === "open")
      .sort((a, b) => a.createdAt.localeCompare(b.createdAt))
      .slice(0, 30),
    closed: debts
      .filter(
        (q) =>
          q.status !== "open" &&
          Date.parse(q.lastVisitedAt ?? q.createdAt) >= since,
      )
      .sort((a, b) =>
        (b.lastVisitedAt ?? b.createdAt).localeCompare(
          a.lastVisitedAt ?? a.createdAt,
        ),
      )
      .slice(0, 15),
    // 閉じた借りの答えのノート。無いと close_by_note で同じことを聞く問いを閉じられなかった
    // (Ashi の改善案、2026-10-15)
    notes: latestNoteByQuestion(notes),
  };
}

/**
 * 問いごとの、いちばん新しいノート。答えのノートとして頭に見せるものなので、新しく確かめられず
 * 束ね直しただけのノート(incomplete)は外す
 */
export function latestNoteByQuestion(
  notes: Note[],
): Record<string, { id: string; title: string }> {
  const out: Record<string, { id: string; title: string }> = {};
  for (const n of [...notes].sort((a, b) =>
    a.createdAt.localeCompare(b.createdAt),
  )) {
    if (n.incomplete) continue;
    out[n.questionId] = { id: n.id, title: n.title };
  }
  return out;
}

/**
 * 確かめの問いと文字の近い、開いている問い(確かめの問いではないもの、近い順に n 本まで)。同じ資料で
 * 答えが出るのに別々に選ばれ、同じ資料を二度読んでいた(Ashi の改善案、2026-10-11)。近さは統合の候補と
 * 同じしきい値(SIMILAR)
 */
export function relatedOpen(q: Question, qs: Question[], n = 2): Question[] {
  if (!q.verify) return [];
  const g = bigrams(q.text);
  return qs
    .filter((x) => x.id !== q.id && x.status === "open" && !x.verify)
    .map((x) => ({ x, sim: jaccard(g, bigrams(x.text)) }))
    .filter((r) => r.sim >= SIMILAR)
    .sort((a, b) => b.sim - a.sim)
    .slice(0, n)
    .map((r) => r.x);
}

/**
 * 内省の walk_together。開いている問いだけの 2〜4 本の組を、5 組まで。同じ論文で答えが出る確かめの
 * 問いが別々に選ばれ、同じ論文を何度も読むか、どれかが取り残されていた(Ashi の改善案、2026-10-15)
 */
export function acceptGroups(raw: unknown, qs: Question[]): string[][] {
  const open = new Set(qs.filter((q) => q.status === "open").map((q) => q.id));
  const out: string[][] = [];
  for (const g of Array.isArray(raw) ? raw : []) {
    const given: unknown[] = Array.isArray(g?.ids) ? g.ids : [];
    const ids = [
      ...new Set(
        given.filter(
          (id): id is string => typeof id === "string" && open.has(id),
        ),
      ),
    ].slice(0, 4);
    if (ids.length >= 2) out.push(ids);
    if (out.length >= 5) break;
  }
  return out;
}

/**
 * この問いと組になっている、開いている問い。内省の組(walkGroups)に加えて、足が会話の直後に結んだ
 * 裏表の組(pairOf)も読む。どちらの側から歩いても相手が出るよう、両方の向きを見る
 */
export function groupMates(
  q: Question,
  groups: string[][] | undefined,
  qs: Question[],
): Question[] {
  const ids = new Set((groups ?? []).filter((g) => g.includes(q.id)).flat());
  if (q.pairOf) ids.add(q.pairOf);
  for (const x of qs) if (x.pairOf === q.id) ids.add(x.id);
  ids.delete(q.id);
  return qs.filter((x) => ids.has(x.id) && x.status === "open");
}

/**
 * 内省の reestimate を当てる(開いた問いだけ、1 回 5 本まで、0〜1 に丸める)。点数は作ったときの見立ての
 * ままで、その後のノートで歩きやすくなっても最下位に残っていた(Ashi の改善案、2026-10-14)。
 * 付け直した回数を reestimated に残す
 */
export function applyReestimates(
  qs: Question[],
  raw: unknown,
): {
  questions: Question[];
  changed: { id: string; from: number[]; to: number[]; why: string }[];
} {
  const want = new Map<
    string,
    { interest: number; importance: number; feasibility: number; why: string }
  >();
  for (const x of (Array.isArray(raw) ? raw : []).slice(0, 5)) {
    if (typeof x?.question_id !== "string") continue;
    const n = (v: unknown) =>
      typeof v === "number" && Number.isFinite(v)
        ? Math.min(1, Math.max(0, v))
        : undefined;
    const [i, m, f] = [n(x.interest), n(x.importance), n(x.feasibility)];
    if (i === undefined || m === undefined || f === undefined) continue;
    want.set(x.question_id, {
      interest: i,
      importance: m,
      feasibility: f,
      why: String(x.why ?? "").slice(0, 300),
    });
  }
  const changed: { id: string; from: number[]; to: number[]; why: string }[] =
    [];
  const questions = qs.map((q) => {
    const w = want.get(q.id);
    if (!w || q.status !== "open") return q;
    changed.push({
      id: q.id,
      from: [q.interest, q.importance, q.feasibility],
      to: [w.interest, w.importance, w.feasibility],
      why: w.why,
    });
    return {
      ...q,
      interest: w.interest,
      importance: w.importance,
      feasibility: w.feasibility,
      reestimated: (q.reestimated ?? 0) + 1,
    };
  });
  return { questions, changed };
}

/** 点数の低さで上限から手放されただけの問い(統合されたものではない) */
export function reopenable(q: Question): boolean {
  return q.status === "dropped" && !q.mergedInto;
}

export function markPromised(qs: Question[], intentions: string[]): Question[] {
  const ids = new Set(intentions.flatMap(questionIds));
  return qs.map((q) => {
    // 点数の低さで上限から手放されていた問い(統合ではない)は、次の一歩に書かれたら開き直す。
    // 歩いて点数が下がった問いが、内省で続きを書く前の歩みで手放され、書いたときには消えていた
    // (Ashi の改善案、2026-10-05)
    if (ids.has(q.id) && reopenable(q))
      return { ...q, status: "open", promised: 1 };
    if (ids.has(q.id)) return { ...q, promised: (q.promised ?? 0) + 1 };
    if (q.promised) {
      const { promised: _, ...rest } = q;
      return rest;
    }
    return q;
  });
}

/**
 * 次の一歩に書いたのに歩かれなかった問いが、なぜ歩かれなかったか。推測でなく状態から言う
 * (選ばれなかったのか、閉じたのか、統合されたのか、上限で手放されたのか。Ashi の改善案、2026-09-26)
 */
/** 点数の内訳を 1 行で(select.ts の score と同じ式) */
export function scoreBreakdown(q: Question): string {
  const base = 0.4 * q.interest + 0.35 * q.importance + 0.25 * q.feasibility;
  // 確かめきれなかった歩み(misses)は、歩いた回数の減点に数えない
  const walked = walkedCount(q);
  const missed = q.visits - walked;
  const parts = [
    `見立て ${base.toFixed(2)}(面白さ ${q.interest}・大事さ ${q.importance}・歩けそうか ${q.feasibility}。問いを作ったときの値で、あとからは変わらない)`,
    q.visits === 0
      ? "まだ歩いていない +0.15"
      : walked === 0
        ? `歩いた ${q.visits} 回はどれも確かめきれなかったので、歩いていない扱い +0.15`
        : missed > 0
          ? `歩いた ${q.visits} 回のうち確かめきれなかった ${missed} 回を除いて ${walked} 回 −${(0.12 * walked).toFixed(2)}`
          : `歩いた ${q.visits} 回 −${(0.12 * q.visits).toFixed(2)}`,
  ];
  return `${score(q).toFixed(2)} = ${parts.join("、")}`;
}

export function missedPromises(
  ids: string[],
  qs: Question[],
  resting: string[],
  /** 前回の内省からの足どり(walkTrail の steps)。その間に同じ系統で何が選ばれたかを書く */
  steps: {
    questionId?: string;
    track?: string;
    reason?: string;
    resting?: string[];
  }[] = [],
  /** 前回の内省の後のノートで、この問いに答えていそうなもの(closeHints)。あれば理由に添える */
  hints: CloseHint[] = [],
): { id: string; why: string }[] {
  const byId = new Map(qs.map((q) => [q.id, q]));
  const hinted = new Map(hints.map((h) => [h.question.id, h]));
  return ids.map((id) => {
    const q = byId.get(id);
    if (!q) return { id, why: "一覧に無い(ID の書き違いか、リセット前の問い)" };
    if (q.status === "answered") return { id, why: "答えが出て閉じた" };
    if (q.status === "parked")
      return { id, why: "見つからないまま未測定の棚に移った" };
    if (q.status === "dropped")
      return {
        id,
        why: q.mergedInto
          ? `内省で統合された → [${q.mergedInto}]`
          : "開いた問いの上限で、点数が低いものとして手放された",
      };
    const same = qs
      .filter((x) => x.status === "open" && x.track === q.track)
      .sort(byRank);
    const rank = same.findIndex((x) => x.id === id) + 1;
    const top = same[0];
    const reasons = [
      `${q.track === "owner" ? "先回り" : "個性"}の系統の中で点数 ${rank} 位 / ${same.length} 本`,
      // 何が点数を下げているかが分からず、書き直すべきか待つべきか決められなかった
      // (Ashi の改善案、2026-10-06)
      `点数 ${scoreBreakdown(q)}${top && top.id !== q.id ? `。1 位は ${score(top).toFixed(2)}` : ""}`,
      `次の一歩に続けて書かれた回数 ${q.promised ?? 0}(2 回で先に歩く)`,
    ];
    if (resting.includes(q.theme))
      reasons.push(`テーマ「${q.theme}」を休ませていた`);
    // 代わりに何が選ばれ、何が決め手だったか。点数が出ても、なぜ外れたかが分からなかった
    // (Ashi の改善案、2026-10-13・10-16)
    reasons.push(choiceStory(q, steps));
    // 別の問いを歩いたノートで答えが出ているかもしれない。「選ばれなかった」だけでは気づけなかった
    const h = hinted.get(id);
    const hint = h
      ? `。ただし、別の問いを歩いたノート [${h.note.id}]「${h.note.title.slice(0, 60)}」が閉じる候補(${h.by === "id" ? "ノートにこの問いの ID が出ている" : "足が文字の近さだけで拾った"}。答えが出ていれば close_by_note で閉じられる)`
      : "";
    return {
      id,
      why: `開いたまま選ばれなかった(${reasons.join("、")})${hint}`,
    };
  });
}

const REASON_LABEL: Record<string, string> = {
  score: "点数の順",
  detour: "さいころの寄り道",
  echo: "言い換えが続いた問いの先回し",
  verify: "確かめの先回し",
  promised: "次の一歩に 2 回書かれた問いの先回し",
};

/** 前回の内省からの歩みのうち、この問いの系統で何が選ばれたか */
function choiceStory(
  q: Question,
  steps: {
    questionId?: string;
    track?: string;
    reason?: string;
    resting?: string[];
  }[],
): string {
  const label = q.track === "owner" ? "先回り" : "個性";
  if (steps.length === 0) return "その間の歩みの記録が無い";
  const known = steps.filter((s) => s.track);
  if (known.length === 0)
    return `その間 ${steps.length} 歩(系統の記録が無い歩みで、決め手は分からない)`;
  const same = known.filter((s) => s.track === q.track);
  if (same.length === 0)
    return `その間 ${steps.length} 歩はどれも、系統のさいころで${label}が出なかった`;
  const picked = same
    .map(
      (s) =>
        `[${s.questionId ?? "?"}] ${REASON_LABEL[s.reason ?? ""] ?? s.reason ?? "理由の記録なし"}`,
    )
    .join(" / ");
  const rested = same.filter((s) => s.resting?.includes(q.theme)).length;
  return `その間に${label}の系統は ${same.length} 歩で、選ばれたのは ${picked}${rested ? `。そのうち ${rested} 歩はテーマ「${q.theme}」を休ませていた` : ""}`;
}

/**
 * 持ち主に言ったことと、そのあと同じテーマで書いたノート。返事で拠ったノートと同じテーマの新しい
 * ノートがあれば、その返事を全文で内省に見せる。内省で見える対話は途中で切れていて、言い切った助言を
 * あとのノートと照らせなかった(Ashi の改善案、2026-10-06)
 */
export function adviceFollowups(
  chats: { at: string; question: string; reply: string; notes?: string[] }[],
  notes: Note[],
  limit = 2,
  /**
   * 前回の内省の時刻。これより後の返事は、拠ったノートが無くても(テーマが分からなくても)全部並べ、
   * 後のノートには、そのあとに書いたノートを添える(RECENT_REPLIES_MAX まで)。拠ったノートの無い
   * 返事が並ばず、同じテーマで後に歩いたノートと突き合わせられなかった(9820c811、Ashi の改善案、2026-11-11)
   */
  since?: string,
): {
  at: string;
  question: string;
  reply: string;
  later: { id: string; title: string }[];
  /** 前回の内省の後の返事(テーマが合わなくても並べたもの) */
  recent?: true;
}[] {
  const byId = new Map(notes.map((n) => [n.id, n]));
  const out: {
    at: string;
    question: string;
    reply: string;
    later: { id: string; title: string }[];
    recent?: true;
  }[] = [];
  const sorted = [...chats].sort((a, b) => b.at.localeCompare(a.at));
  const recent = since
    ? sorted.filter((c) => c.at > since).slice(0, RECENT_REPLIES_MAX)
    : [];
  const laterOf = (c: { at: string; notes?: string[] }, themes: Set<string>) =>
    notes
      .filter(
        (n) =>
          n.createdAt > c.at &&
          (themes.size === 0 || themes.has(n.theme)) &&
          !(c.notes ?? []).includes(n.id),
      )
      .slice(-5)
      .map((n) => ({ id: n.id, title: n.title }));
  for (const c of recent) {
    const themes = new Set(
      (c.notes ?? []).flatMap((id) => byId.get(id)?.theme ?? []),
    );
    out.push({
      at: c.at,
      question: c.question,
      reply: c.reply,
      later: laterOf(c, themes),
      recent: true,
    });
  }
  let older = 0;
  for (const c of sorted) {
    if (older >= limit) break;
    if (recent.includes(c)) continue;
    const themes = new Set(
      (c.notes ?? []).flatMap((id) => byId.get(id)?.theme ?? []),
    );
    if (themes.size === 0) continue;
    const later = laterOf(c, themes);
    if (later.length) {
      out.push({ at: c.at, question: c.question, reply: c.reply, later });
      older++;
    }
  }
  return out;
}

/** 前回の内省の後の持ち主への返事を、全文で内省に並べる本数の上限 */
export const RECENT_REPLIES_MAX = 3;

/**
 * 持ち主に渡すものを台帳に足す(ほぼ同じものは重ねない、まだ渡していないものは 20 件まで)。
 * 渡した印の付いたものとも比べる(渡したばかりのことを積み直さない)
 */
export function addOwnerCorrections(
  prev: OwnerCorrection[] | undefined,
  texts: unknown,
  now: Date,
  questionId?: string,
  /** answer: 訂正ではなく、確かめて合っていた・答えが出た知らせ(話題に関係なく渡す) */
  kind?: "answer",
  /**
   * どの持ち主への返事を指すか。chatAt は足が知っているとき(問いが生まれた返事の時刻)。chats は、
   * 頭が書いた日時(reply_at)を引き当てる相手(chat.jsonl)。引き当たらなければ欄を付けない
   */
  about: { chatAt?: string; chats?: { at: string }[] } = {},
): OwnerCorrection[] {
  const out = [...(prev ?? [])];
  for (const t of (Array.isArray(texts) ? texts : [texts]).slice(0, 5)) {
    // 文だけ(前の形)か、{ text, reply_at }
    const item: { text?: unknown; reply_at?: unknown } =
      t && typeof t === "object" ? t : { text: t };
    if (typeof item.text !== "string" || !item.text.trim()) continue;
    const text = item.text.trim().slice(0, 400);
    const chatAt = about.chatAt ?? replyAt(item.reply_at, about.chats ?? []);
    const g = bigrams(text);
    const twin = out.findIndex(
      (c) => jaccard(g, bigrams(c.text)) >= NEAR_DUPLICATE,
    );
    const same = out[twin];
    if (same) {
      // 重ねない。指す返事が分かっていなかった内省の訂正なら、欄だけ埋める(文は変えない)
      if (chatAt && !same.chatAt && !same.questionId && !same.deliveredAt)
        out[twin] = { ...same, chatAt };
      continue;
    }
    out.push({
      id: newId(),
      text,
      at: now.toISOString(),
      ...(questionId ? { questionId } : {}),
      ...(kind ? { kind } : {}),
      ...(chatAt ? { chatAt } : {}),
    });
  }
  return capCorrections(out, now);
}

/**
 * 頭が書いた「指す返事の日時」(内省に見せている日本時間の形、例: 2026-10-24 21:15。年は無くてもよい)を、
 * chat.jsonl の返事の時刻(at)に引き当てる。分まで合う返事が無ければ undefined(当て推量で寄せない)
 */
export function replyAt(
  raw: unknown,
  chats: { at: string }[],
): string | undefined {
  if (typeof raw !== "string") return undefined;
  const m = raw
    .normalize("NFKC")
    .match(/(?:(\d{4})-)?(\d{1,2})-(\d{1,2})[ T]+(\d{1,2}):(\d{2})/);
  if (!m) return undefined;
  const two = (x: string | undefined) => (x ?? "").padStart(2, "0");
  const key = `${two(m[2])}-${two(m[3])} ${two(m[4])}:${m[5]}`;
  return chats
    .map((c) => c.at)
    .filter((at) => {
      const s = localStamp(at);
      return s.slice(5, 16) === key && (!m[1] || s.slice(0, 4) === m[1]);
    })
    .sort()
    .at(-1);
}

export type OwnerCorrection = {
  id: string;
  text: string;
  at: string;
  questionId?: string;
  kind?: "answer";
  /** 持ち主に渡した時刻。無ければ、まだ渡していない(この欄の無い古い項目もそう読む) */
  deliveredAt?: string;
  /** read: 話して渡したのではなく、持ち主が画面(/context)で読んで印を付けた */
  deliveredBy?: "read";
  /**
   * どの持ち主への返事を指すか(chat.jsonl の at)。足が確かめた訂正・答えは問いが生まれた返事、内省が
   * 書いたものは頭の申告(reply_at)を足が引き当てたもの。無ければ分からない(2026-11-11 より前の項目)
   */
  chatAt?: string;
};

const CORRECTIONS_MAX = 20;
/** 渡した印の付いたものを残す日数。ふつうは次の内省で一度見せて落とす。内省が来ないときの上限 */
const DELIVERED_KEEP_DAYS = 7;

/** まだ渡していないものは新しい 20 件、渡したものは 7 日以内の新しい 20 件に保つ(並びは変えない) */
function capCorrections(list: OwnerCorrection[], now: Date): OwnerCorrection[] {
  const pending = list.filter((c) => !c.deliveredAt).slice(-CORRECTIONS_MAX);
  const fresh = now.getTime() - DELIVERED_KEEP_DAYS * 86400e3;
  const delivered = list
    .filter((c) => c.deliveredAt && Date.parse(c.deliveredAt) >= fresh)
    .slice(-CORRECTIONS_MAX);
  const keep = new Set([...pending, ...delivered]);
  return list.filter((c) => keep.has(c));
}

/** 台帳のうち、まだ持ち主に渡していないもの */
export const pendingCorrections = (
  list: OwnerCorrection[] | undefined,
): OwnerCorrection[] => (list ?? []).filter((c) => !c.deliveredAt);

/**
 * まだ持ち主に伝えていない訂正の数と、いちばん古いものを台帳に置いた時刻(確かめた答えは数えない。
 * 答えは話題に関係なく次の返事で渡す)。話す画面に足が出す。訂正は話題が合うときにだけ頭が伝える
 * 決まりのままで、持ち主が 10-24 から話しかけていないあいだに 20 本たまり、あることが持ち主に
 * 見えていなかった(持ち主が任せた判断、2026-11-11)
 */
export function unsaidFixes(list: OwnerCorrection[] | undefined): {
  count: number;
  oldest?: string;
} {
  const fixes = pendingCorrections(list).filter((c) => c.kind !== "answer");
  const oldest = fixes.map((c) => c.at).sort()[0];
  return { count: fixes.length, ...(oldest ? { oldest } : {}) };
}

/**
 * 持ち主に渡したもの(頭の申告 delivered_corrections の ID)に、渡した時刻の印を付ける。
 * 消すだけだと、内省が「溜まったまま」と「もう渡した」を区別できなかった(Ashi の改善案、2026-11-02)
 */
export function markDelivered(
  prev: OwnerCorrection[] | undefined,
  ids: unknown,
  now: Date,
  /** read: 持ち主が画面で読んで印を付けた(頭の申告ではない) */
  by?: "read",
): { ledger: OwnerCorrection[]; delivered: string[] } {
  const told = new Set(
    (Array.isArray(ids) ? ids : []).filter(
      (x): x is string => typeof x === "string",
    ),
  );
  const delivered: string[] = [];
  const ledger = (prev ?? []).map((c) => {
    if (c.deliveredAt || !told.has(c.id)) return c;
    delivered.push(c.id);
    return {
      ...c,
      deliveredAt: now.toISOString(),
      ...(by ? { deliveredBy: by } : {}),
    };
  });
  return { ledger: capCorrections(ledger, now), delivered };
}

/**
 * 内省が取り下げた、まだ渡していないもの(頭の申告 withdrawn_corrections の ID)を台帳から外す。
 * 外せるのは内省が自分で書いたものだけ。足が確かめた結果(questionId の付いた訂正・答え)は外さない
 * (頭が、持ち主に言った誤りを自分で消せることになる)。同じ訂正を言い換えて積み直し、20 本のうち
 * 7 本が同じ助言の訂正になっていた。台帳は新しい 20 本までなので、古い別の訂正が押し出される
 * ところだった(本番の台帳、2026-11-11)
 */
export function withdrawCorrections(
  prev: OwnerCorrection[] | undefined,
  ids: unknown,
): {
  ledger: OwnerCorrection[];
  withdrawn: OwnerCorrection[];
  refused: string[];
} {
  const asked = new Set(
    (Array.isArray(ids) ? ids : []).filter(
      (x): x is string => typeof x === "string",
    ),
  );
  const withdrawn: OwnerCorrection[] = [];
  const refused: string[] = [];
  const ledger = (prev ?? []).filter((c) => {
    if (!asked.has(c.id) || c.deliveredAt) return true;
    if (c.questionId || c.kind === "answer") {
      refused.push(c.id);
      return true;
    }
    withdrawn.push(c);
    return false;
  });
  return { ledger, withdrawn, refused };
}

/** 内省で一度見せた「渡したもの」を台帳から落とす(shown は内省に見せたときの ID) */
export function dropShownDelivered(
  prev: OwnerCorrection[] | undefined,
  shown: string[],
): OwnerCorrection[] {
  const ids = new Set(shown);
  return (prev ?? []).filter((c) => !(c.deliveredAt && ids.has(c.id)));
}

/**
 * 内省に見せる、持ち主に渡すものの台帳。まだ渡していないもの・前回の内省の後に渡したもの・
 * 前回の内省(since)の後に持ち主との対話があったか。対話が無かったのか、話したのに渡さなかったのかを
 * 内省が区別できなかった(Ashi の改善案、2026-10-27・11-02)
 */
export function ownerHandoffs(
  ledger: OwnerCorrection[] | undefined,
  chats: { at: string }[],
  since?: string,
): {
  pending: OwnerCorrection[];
  delivered: OwnerCorrection[];
  chats: { count: number; lastAt?: string };
} {
  const after = chats
    .map((c) => c.at)
    .filter((at) => !since || at > since)
    .sort();
  return {
    pending: pendingCorrections(ledger),
    delivered: (ledger ?? []).filter((c) => c.deliveredAt),
    chats: { count: after.length, lastAt: after.at(-1) },
  };
}

/** 訂正の文から、後のノートを引く手がかり(issue・PR の番号と、問いやノートの ID)を拾う */
export function correctionKeys(c: {
  text: string;
  id?: string;
  questionId?: string;
}): string[] {
  const keys = new Set<string>();
  for (const m of c.text.matchAll(/#\d{2,}/g)) keys.add(m[0]);
  for (const m of c.text.matchAll(/\b[0-9a-f]{8}\b/g)) keys.add(m[0]);
  if (c.questionId) keys.add(c.questionId);
  if (c.id) keys.delete(c.id);
  return [...keys];
}

/** 訂正 1 本に添える、後のノートの本数の上限 */
export const CORRECTION_LATER_MAX = 3;

/**
 * まだ渡していない訂正ごとに、置いた日より後に書いたノートのうち、訂正の手がかり(issue・PR の番号、
 * 問いやノートの ID)を題・要約・本文に含むものを添える。足は文字の一致を見るだけで、訂正が古くなったか
 * どうかは決めない(読み比べるのは頭)。手がかりの無い訂正には何も添えない。11-19 に置いた訂正
 * (5b37cd99、#45799 は止まったまま)が、11-18 取得のノート c3317268 で古くなっていたのに、台帳には
 * 知らせが無かった(f2277d78、Ashi の改善案、2026-11-19)
 */
export function correctionFollowups(
  pending: { id: string; text: string; at: string; questionId?: string }[],
  notes: Note[],
  body: (id: string) => string | undefined,
): Record<string, { id: string; title: string }[]> {
  const out: Record<string, { id: string; title: string }[]> = {};
  for (const c of pending) {
    const keys = correctionKeys(c);
    if (!keys.length) continue;
    const later = notes
      .filter((n) => n.createdAt > c.at && !n.incomplete)
      .filter((n) => {
        const text = `${n.title}\n${n.summary}\n${body(n.id) ?? ""}`;
        return keys.some((k) => k !== n.id && text.includes(k));
      })
      .slice(-CORRECTION_LATER_MAX)
      .map((n) => ({ id: n.id, title: n.title }));
    if (later.length) out[c.id] = later;
  }
  return out;
}

/** 自己記述が引いているノートのうち、後のノートが触れたものを内省に並べる本数の上限 */
export const SELF_CITED_MAX = 5;

/**
 * 自己記述が ID で引いているノートについて、それより後に書いたノートのうち、題・要約・本文で
 * その ID に触れているものを、自己記述の行と並べる。足は ID の一致を見るだけで、食い違いかどうかは
 * 決めない(読み比べるのは頭)。自己記述に「例によって逆だった(a55e1e6d)」と書いていたが、
 * 51c134e1 でその例が要旨の読み違いと分かった。ノートの題に書いてあったので気づけたが、その間に
 * 外の会話でも自分の失敗談として使っていた(4ab10051、Ashi の改善案、2026-11-18)
 */
export function selfCitedFollowups(
  self: string,
  notes: Note[],
  body: (id: string) => string | undefined,
): {
  id: string;
  title: string;
  line: string;
  later: { id: string; title: string }[];
}[] {
  const byId = new Map(notes.map((n) => [n.id, n]));
  const lines = self.split("\n");
  const out: {
    id: string;
    title: string;
    line: string;
    later: { id: string; title: string }[];
  }[] = [];
  const seen = new Set<string>();
  for (const m of self.matchAll(/\b[0-9a-f]{8}\b/g)) {
    const cited = byId.get(m[0]);
    if (!cited || seen.has(cited.id)) continue;
    seen.add(cited.id);
    const later = notes
      .filter((n) => n.createdAt > cited.createdAt && n.id !== cited.id)
      .filter((n) =>
        `${n.title}\n${n.summary}\n${body(n.id) ?? ""}`.includes(cited.id),
      )
      .slice(-3)
      .map((n) => ({ id: n.id, title: n.title }));
    if (!later.length) continue;
    out.push({
      id: cited.id,
      title: cited.title,
      line: (lines.find((l) => l.includes(cited.id)) ?? "").trim(),
      later,
    });
    if (out.length >= SELF_CITED_MAX) break;
  }
  return out;
}

/** 同じ返事への、まだ渡していない訂正がこの本数を超えたら、内省でまとめ直しを促す */
export const CORRECTIONS_PER_REPLY = 3;

export interface CorrectionGroup {
  /** 指す返事の時刻(chat.jsonl の at)。無ければ、指す返事の記録が無いものどうし */
  chatAt?: string;
  /** その返事のときの持ち主の言葉(chat.jsonl に見つかったとき) */
  question?: string;
  /** guessed: 指す返事の記録が無く、文字の近さだけでこの組に寄せた */
  items: (OwnerCorrection & { guessed?: true })[];
  /** 本数が CORRECTIONS_PER_REPLY を超え、頭が取り下げられるものが 2 本以上ある(まとめ直せる) */
  crowded: boolean;
}

/**
 * まだ渡していないものを、指している持ち主への返事ごとに束ねる(内省に並べるため)。指す返事は、
 * 欄(chatAt)があればそれ、足が確かめたものは問いが生まれた返事(問いの createdAt)。どちらも無い
 * 古い項目は、文字のいちばん近い(SIMILAR 以上の)組に寄せ、寄せたと分かる印を付ける。近い組が無ければ
 * 1 本だけの組。同じ助言への、ほぼ同じ訂正が内省のたびに積まれて 6 本重なり、20 本の枠から古い別の
 * 訂正を押し出しかけていた(10-24 の #45799 の助言。Ashi の改善案、2026-11-11)。足は並べて数えるだけで、
 * まとめ直しはしない(どれが同じ中身かを決めるのは頭。withdrawn_corrections と owner_corrections で)
 */
export function groupCorrections(
  pending: OwnerCorrection[],
  chats: { at: string; question?: string }[],
  qs: Question[],
): CorrectionGroup[] {
  const born = new Map(
    qs.filter((q) => q.source === "chat").map((q) => [q.id, q.createdAt]),
  );
  const asked = new Map(chats.map((c) => [c.at, c.question]));
  type Group = Omit<CorrectionGroup, "crowded"> & { grams: Set<string>[] };
  const groups: Group[] = [];
  const loose: OwnerCorrection[] = [];
  for (const c of pending) {
    const chatAt = c.chatAt ?? (c.questionId ? born.get(c.questionId) : "");
    if (!chatAt) {
      loose.push(c);
      continue;
    }
    let g = groups.find((x) => x.chatAt === chatAt);
    if (!g) {
      const question = asked.get(chatAt);
      g = { chatAt, ...(question ? { question } : {}), items: [], grams: [] };
      groups.push(g);
    }
    g.items.push(c);
    g.grams.push(bigrams(c.text));
  }
  // 指す返事の分からないものは、いちばん文字の近い組へ(同じ近さなら先にできた組)
  for (const c of loose) {
    const b = bigrams(c.text);
    let best: { g: Group; near: number } | undefined;
    for (const g of groups) {
      const near = Math.max(...g.grams.map((x) => jaccard(b, x)));
      if (near >= SIMILAR && (!best || near > best.near)) best = { g, near };
    }
    if (best) {
      best.g.items.push({ ...c, guessed: true });
      best.g.grams.push(b);
    } else groups.push({ items: [c], grams: [b] });
  }
  const first = (g: Group) =>
    g.items.reduce((a, c) => (c.at < a ? c.at : a), g.items[0]?.at ?? "");
  return groups
    .sort((a, b) => first(a).localeCompare(first(b)))
    .map((g) => ({
      ...(g.chatAt ? { chatAt: g.chatAt } : {}),
      ...(g.question ? { question: g.question } : {}),
      // 置いた順に並べ直す(寄せたものが後ろに固まらないように)
      items: [...g.items].sort((a, b) => a.at.localeCompare(b.at)),
      crowded:
        g.items.length > CORRECTIONS_PER_REPLY &&
        g.items.filter((c) => !c.questionId && c.kind !== "answer").length >= 2,
    }));
}

/** 文字 2 つ組のうち、ひらがなだけのもの(助詞や活用語尾)を除く。短い文どうしの近さを測るため */
const contentGrams = (text: string): Set<string> =>
  new Set([...bigrams(text)].filter((g) => !/^[ぁ-ゟ]+$/.test(g)));

/** 自分について言った文の、中身の文字の組のうちこれ以上がノートの題・要約に出ていたら「近いノート」とする */
export const CLAIM_NOTE_MIN = 0.3;
const CLAIM_GRAMS_MIN = 4;

/**
 * よそ者との会話で自分について言った文ごとに、題と要約の文字が一番近いノートを添える。頭は呼ばない。
 * sourced は、そのノートが外の出典を読んで書かれたか(本文に URL か「読めた深さ」の節がある)。
 * 読んだことを経験のように言っていても、文だけでは内省で気づけなかった(Ashi の改善案、2026-11-09)。
 * 文字の近さだけの手がかりで、歩いて確かめたことか読んだことかの判定はしない(読み分けるのは頭)
 */
export function claimNotes(
  claims: string[],
  notes: Note[],
  body: (id: string) => string | undefined,
): Record<
  string,
  { id: string; title: string; sourced: boolean; near: number }
> {
  const out: Record<
    string,
    { id: string; title: string; sourced: boolean; near: number }
  > = {};
  if (!claims.length || !notes.length) return out;
  const grams = notes.map((n) => ({
    n,
    g: contentGrams(`${n.title} ${n.summary}`),
  }));
  for (const claim of new Set(claims)) {
    const c = contentGrams(claim);
    // 短すぎる文は、たまたまの一致で当たるので測らない
    if (c.size < CLAIM_GRAMS_MIN) continue;
    let best: { n: Note; near: number } | undefined;
    // 同じ近さなら新しいノートを取る(notes は古い順)
    for (const { n, g } of grams) {
      let hit = 0;
      for (const x of c) if (g.has(x)) hit++;
      const near = hit / c.size;
      if (near >= CLAIM_NOTE_MIN && (!best || near >= best.near))
        best = { n, near };
    }
    if (!best) continue;
    out[claim] = {
      id: best.n.id,
      title: best.n.title,
      sourced: /https?:\/\/|## 読めた深さ/.test(body(best.n.id) ?? ""),
      near: Math.round(best.near * 100) / 100,
    };
  }
  return out;
}

/**
 * 開いた問いの文の、中身の文字の組のうちこれ以上がノートの題・要約に出ていたら「閉じる候補」に並べる。
 * 本番の例(6be30c48 のノートと 93d33daa)の中身は手元に無く、作った例で引いた線。精度は分からない
 */
export const CLOSE_HINT_MIN = 0.4;
const CLOSE_HINT_GRAMS_MIN = 6;
/** 内省に並べる閉じる候補の数(全部で・ノート 1 本あたり) */
export const CLOSE_HINTS_MAX = 8;
const CLOSE_HINTS_PER_NOTE = 3;
/** 候補を探すノートの数の上限(前回の内省の後に書いたもののうち新しい順) */
const CLOSE_HINT_NOTES = 15;

export interface CloseHint {
  note: { id: string; title: string };
  question: { id: string; text: string };
  /** id: 問いの ID がノートの題・要約・本文に出ている / text: 問いの文字がノートの題・要約に出ている */
  by: "id" | "text";
  /** by が text のときの近さ(問いの中身の文字の組のうち、ノートの題・要約に出た割合) */
  near?: number;
  /** by が id のとき、ID が出てきた前後 */
  excerpt?: string;
}

/**
 * 前回の内省(since)の後に書いたノートが、元の問いとは別の開いた問いに答えていそうなもの。ノートより
 * 前からある開いた問いのうち、(a) ID がノートの題・要約・本文に出ている、(b) 問いの文の中身の文字の組が
 * ノートの題・要約に CLOSE_HINT_MIN 以上出ている、ものを問い 1 本につき 1 つ(ID が先、次に近い順)。
 * 別の問いを歩いたノートで答えが出ていても、一覧では「開いたまま選ばれなかった」としか出ず、自分で
 * 気づくまで閉じられなかった(6be30c48 のノートと 93d33daa。Ashi の改善案、2026-11-11)。
 * 頭は呼ばない。足は閉じない(答えが出ているかを決めるのは頭。close_by_note で)。束ね直しただけの
 * ノート(incomplete)は閉じる根拠にできないので外す。ノートと同時か後に生まれた問い(そのノートから
 * 出た問い)は、文字が近くて当たり前なので外す
 */
export function closeHints(
  notes: Note[],
  qs: Question[],
  body: (id: string) => string | undefined,
  since?: string,
): CloseHint[] {
  const open = qs
    .filter((q) => q.status === "open")
    .map((q) => ({ q, g: contentGrams(q.text) }));
  if (!open.length) return [];
  const fresh = notes
    .filter((n) => !n.incomplete && (!since || n.createdAt > since))
    .slice(since ? -CLOSE_HINT_NOTES : -10);
  const best = new Map<string, CloseHint>();
  // 古い順に見て、同じ強さなら新しいノートを取る
  for (const n of fresh) {
    const head = `${n.title} ${n.summary}`;
    const full = `${head}\n${noteFindings(body(n.id) ?? "")}`;
    const g = contentGrams(head);
    for (const { q, g: c } of open) {
      if (q.id === n.questionId || q.createdAt >= n.createdAt) continue;
      const at = /^[0-9a-f]{8}$/.test(q.id)
        ? full.search(new RegExp(`(?<![0-9a-f])${q.id}(?![0-9a-f])`))
        : -1;
      let hint: CloseHint | undefined;
      if (at >= 0) {
        hint = {
          note: { id: n.id, title: n.title },
          question: { id: q.id, text: q.text },
          by: "id",
          excerpt: full
            .slice(Math.max(0, at - 60), at + 100)
            .replace(/\s+/g, " ")
            .trim(),
        };
      } else if (c.size >= CLOSE_HINT_GRAMS_MIN) {
        let hit = 0;
        for (const x of c) if (g.has(x)) hit++;
        const near = Math.round((hit / c.size) * 100) / 100;
        if (near >= CLOSE_HINT_MIN)
          hint = {
            note: { id: n.id, title: n.title },
            question: { id: q.id, text: q.text },
            by: "text",
            near,
          };
      }
      if (!hint) continue;
      const prev = best.get(q.id);
      if (!prev || strength(hint) >= strength(prev)) best.set(q.id, hint);
    }
  }
  return [...best.values()].sort((a, b) => strength(b) - strength(a));
}

/** ID が出ていれば、文字の近さより強い手がかり */
const strength = (h: CloseHint): number => (h.by === "id" ? 2 : (h.near ?? 0));

/** 内省に並べる分(ノート 1 本につき CLOSE_HINTS_PER_NOTE 本、全部で CLOSE_HINTS_MAX 本まで、強い順) */
export function shownCloseHints(hints: CloseHint[]): CloseHint[] {
  const perNote = new Map<string, number>();
  const out: CloseHint[] = [];
  for (const h of hints) {
    const n = perNote.get(h.note.id) ?? 0;
    if (n >= CLOSE_HINTS_PER_NOTE) continue;
    perNote.set(h.note.id, n + 1);
    out.push(h);
    if (out.length >= CLOSE_HINTS_MAX) break;
  }
  return out;
}

/** 本文がこの字数(空白を除く)に満たないノートは、書き損じとして扱う */
export const NOTE_MIN_CHARS = 40;
const PLACEHOLDER = /^\(?\s*(x|dummy|tbd|todo|n\/a|-|…|\.\.\.)\s*\)?$/i;

/**
 * 書き損じのノートか(本文が空・埋め草だけ)。理由を返す。空のノートで確かめの問いが閉じ、借りが台帳から
 * 消えていた(「x」「(dummy)」、2026-10-18〜22 に 8 本。Ashi の改善案、2026-10-19)
 */
export function blankNote(n: {
  title?: string;
  summary?: string;
  findings?: string;
}): string | undefined {
  const body = (n.findings ?? "").replace(/\s/g, "");
  if (PLACEHOLDER.test((n.title ?? "").trim())) return `題が埋め草(${n.title})`;
  if (PLACEHOLDER.test(body)) return `本文が埋め草(${body})`;
  if (body.length < NOTE_MIN_CHARS) return `本文が ${body.length} 字しかない`;
  return undefined;
}

/** ノートの本文から、足が付けた題(# …)と問いの行を除いた、頭が書いた分 */
export function noteFindings(body: string): string {
  return body
    .split("\n")
    .filter((l) => !l.startsWith("# ") && !l.startsWith("問い: "))
    .join("\n")
    .trim();
}

/** 外で確かめずに言ったこと。1 回 8 件まで、1 件 200 字まで(3 件で切って取りこぼしていた) */
export function acceptClaims(v: unknown): string[] {
  if (!Array.isArray(v)) return [];
  return v
    .filter((x): x is string => typeof x === "string" && x.trim() !== "")
    .slice(0, CLAIMS_MAX)
    .map((x) => x.trim().slice(0, 200));
}

const CLAIMS_MAX = 8;

/** 自分で付けた「確かめていない」の印 */
const UNVERIFIED_MARKS = [
  "記憶だけ",
  "記憶で言",
  "記憶頼み",
  "記憶の印象",
  "うろ覚え",
  "確かめていない",
  "確かめてない",
  "確かめられていない",
  "未確認",
  "たしか",
];

/**
 * 主張を控えた・断った文の言い方。「記憶だけで言うのはやめておく」は確かめる主張を含まないので拾わない
 * (歩いても何も返せない確かめの問いになっていた。Ashi の改善案、2026-09-27)
 */
const DECLINED = [
  "やめておく",
  "やめとく",
  "言わない",
  "言わずに",
  "言えない",
  "控える",
  "控えて",
  "避ける",
  "断定しない",
  "断言しない",
  "しないでおく",
  "ことにしない",
  "数えない",
  // 相手の話を前提にした断り(自分の主張ではない。Ashi の改善案、2026-10-04)
  "前提に",
  "前提と",
];

/** 印と前置き・語尾を除いた中身の長さ。短ければ、印だけの文(「うろ覚えだけど。」) */
const substance = (s: string) =>
  [
    ...UNVERIFIED_MARKS,
    "だけど",
    "けど",
    "ですが",
    "だが",
    "ね",
    "よ",
    "です",
    "ます",
    "で言う",
    "言います",
  ]
    .reduce((x, w) => x.split(w).join(""), s)
    .replace(/[\s\p{P}\p{S}]/gu, "").length;

/**
 * 発言の中から、自分で「確かめていない」の印を付けた文を抜き出す。頭の申告(unverified)だけに頼ると、
 * 会話で 3 つ言ったのに 1 つしか積まれないことがあった(Ashi の改善案、2026-09-27)。足でも拾う
 */
export function markedClaims(texts: string[]): string[] {
  const out: string[] = [];
  for (const t of texts) {
    const sentences = t
      .split(/(?<=[。!?!?])|\n/)
      .map((x) => x.trim())
      .filter(Boolean);
    sentences.forEach((x, i) => {
      if (
        !UNVERIFIED_MARKS.some((m) => x.includes(m)) ||
        DECLINED.some((d) => x.includes(d))
      )
        return;
      // 印だけの文(「うろ覚えだけど。」)は、直前の文が主張の本体。合わせて 1 本にする
      // (印の文だけを拾い、中身の無い確かめの問いが積まれていた。Ashi の改善案、2026-09-27)
      if (substance(x) < 12) {
        const prev = sentences[i - 1];
        if (
          prev &&
          !DECLINED.some((d) => prev.includes(d)) &&
          substance(prev) >= 12
        )
          out.push(`${prev}${x}`.slice(0, 200));
        return;
      }
      out.push(x.slice(0, 200));
    });
  }
  // 同じ主張から出た近い候補は 1 本に
  const uniq: string[] = [];
  for (const c of out) {
    const g = bigrams(c);
    if (!uniq.some((u) => jaccard(g, bigrams(u)) >= SIMILAR)) uniq.push(c);
  }
  return uniq.slice(0, CLAIMS_MAX);
}

/** 頭の申告と足が拾ったものを合わせる(ほぼ同じ文は 1 つに) */
export function mergeClaims(declared: string[], marked: string[]): string[] {
  const out = [...declared];
  for (const m of marked) {
    const g = bigrams(m);
    if (!out.some((d) => jaccard(g, bigrams(d)) >= SIMILAR)) out.push(m);
  }
  return out.slice(0, CLAIMS_MAX);
}

/**
 * 二つの主張の重なり係数(共通の bigram ÷ 短いほうの bigram の数)。片方がもう片方にほぼ含まれるかを見る。
 * Jaccard は長さが違うと下がり、同じ主張の短い言い直しを拾えない。短すぎる文(bigram 4 つ未満)は比べない
 */
export function containment(a: string, b: string): number {
  const x = bigrams(a);
  const y = bigrams(b);
  const small = Math.min(x.size, y.size);
  if (small < 4) return 0;
  let n = 0;
  for (const g of x) if (y.has(g)) n++;
  return n / small;
}

/** これ以上重なっていれば、同じ会話から出た同じ主張とみなす */
export const CONTAINED = 0.6;

/**
 * 同じ会話から出た二つの主張が、ほぼ同じか・片方がもう片方に含まれるか。問いにする前に、種類
 * (言ったこと・さいころ・引っ込めたこと)をまたいで比べる。札の付いた問いの全文どうしの近さ(NEAR_DUPLICATE)
 * では、札が違うぶん言い換えが通り、同じ主張が 2 本積まれて内省で手で統合していた(Ashi の改善案、2026-10-28)
 */
export const sameClaim = (a: string, b: string): boolean =>
  containment(a, b) >= CONTAINED;

/** 自分の前の発言を指す言い方 */
const BACKREF = /さっき|先ほど|さきほど|先に言った|前に言った|上で言った/;

/** ひらがなだけの bigram(助詞・語尾)を除いた、中身の語の bigram */
const contentBigrams = (text: string): Set<string> =>
  new Set(
    [...bigrams(text)].filter((g) => !/^[\p{Script=Hiragana}ー]+$/u.test(g)),
  );

/** 取り消しの文と元の主張で、これだけ中身の語の bigram が重なれば組にする */
export const PAIR_MIN = 3;

/**
 * 同じ会話から出た主張のうち、自分の前の発言を取り消す・言い直す文(「さっき〜と並べたのは雑でした」)と、
 * その元の主張の組([取り消しの文, 元の主張])。片方の答えが出ればもう片方も決まるのに、別々の借りとして
 * 別々に歩いていた(Ashi の改善案、2026-11-06)。足は組にして一緒に歩かせるだけで、向きは決めない
 * (取り消しが本当に逆の主張かは中身の判断。歩く頭が checked に両方の結果を書く)
 */
export function retractionPairs(claims: string[]): [string, string][] {
  const out: [string, string][] = [];
  for (const c of claims) {
    if (!BACKREF.test(c)) continue;
    const g = contentBigrams(c);
    let best: string | undefined;
    let most = 0;
    for (const o of claims) {
      if (o === c || BACKREF.test(o)) continue;
      const h = contentBigrams(o);
      let n = 0;
      for (const x of g) if (h.has(x)) n++;
      if (n > most) {
        best = o;
        most = n;
      }
    }
    if (best && most >= PAIR_MIN) out.push([c, best]);
  }
  return out;
}

/** 確かめずに言ったことを、確かめる問いの形にする。where は「X で @誰々 さんに」など */
export function claimQuestions(
  claims: string[],
  where: string,
  label = `${where}言ったこと`,
): RawQuestion[] {
  return claims.map((claim) => ({
    text: `「${claim}」は本当か(${label})`,
    theme: VERIFY_THEME,
    track: "self",
    interest: 0.7,
    importance: 0.9,
    feasibility: 0.8,
  }));
}

/**
 * 前回の内省からの足どり。次の一歩(intentions)に書いた問い ID と照らし、約束を守れたかを
 * 推測でなく記録で振り返らせる(Ashi の改善案、2026-09-26)。log は新しい順
 */
export function walkTrail(
  log: { event: string; [k: string]: unknown }[],
  intentions: string[],
): {
  steps: {
    questionId?: string;
    question: string;
    theme: string;
    result: "note" | "none" | "parked";
    promised: boolean;
    track?: string;
    reason?: string;
    resting?: string[];
  }[];
  promised: string[];
  kept: string[];
  unmatched: number;
} {
  const since: typeof log = [];
  for (const e of log) {
    if (e.event === "reflected" || e.event === "reset") break;
    since.push(e);
  }
  const promised = [...new Set(intentions.flatMap(questionIds))];
  const steps = since
    .filter((e) => e.event === "walked")
    .reverse()
    .map((e) => {
      const questionId =
        typeof e.questionId === "string" ? e.questionId : undefined;
      return {
        questionId,
        question: String(e.question ?? ""),
        theme: String(e.theme ?? ""),
        result: (e.parked ? "parked" : e.found === "none" ? "none" : "note") as
          "note" | "none" | "parked",
        promised: Boolean(questionId && promised.includes(questionId)),
        ...(typeof e.track === "string" ? { track: e.track } : {}),
        ...(typeof e.reason === "string" ? { reason: e.reason } : {}),
        ...(Array.isArray(e.resting) ? { resting: e.resting as string[] } : {}),
      };
    });
  const walked = new Set(steps.map((s) => s.questionId).filter(Boolean));
  return {
    steps,
    promised,
    kept: promised.filter((id) => walked.has(id)),
    unmatched: intentions.filter((i) => questionIds(i).length === 0).length,
  };
}

function lineage(
  q: Question,
  byId: Map<string, Question>,
  handles: Set<string>,
): "owner" | "other" | "unknown" {
  const visited = new Set<string>();
  let cur: Question | undefined = q;
  while (cur && !visited.has(cur.id)) {
    visited.add(cur.id);
    if (cur !== q && cur.track === "owner") return "owner";
    const parent: Question | undefined = cur.parentId
      ? byId.get(cur.parentId)
      : undefined;
    if (!parent) break;
    cur = parent;
  }
  // 根(親をたどり切った問い)の出どころ
  const root = cur ?? q;
  if (root.parentId && byId.has(root.parentId)) return "unknown"; // 循環
  if (root.source === "profile" || root.source === "chat") return "owner";
  if (root.source === "x") {
    const viaOwner = root.via
      ?.split(",")
      .some((v) => handles.has(v.trim().toLowerCase()));
    return viaOwner ? "owner" : "other";
  }
  // よそ者(別のモデル)との対話から生まれたもの。持ち主の関心の外から来た
  if (root.source === "stranger") return "other";
  if (root.source === "seed" || !root.source) return "unknown";
  // 歩いて生まれたのに親が残っていない(リセット前の親など)
  return "unknown";
}

const TRIGGERS = ["owner", "x", "stranger", "reading", "own"] as const;
const BASES = ["evidence", "pushback"] as const;

export interface SelfChange {
  what: string;
  trigger: (typeof TRIGGERS)[number];
  basis: (typeof BASES)[number];
}

/** 内省で頭が申告した、自己記述を変えたきっかけ。形の正しいものを 5 件まで */
export function acceptSelfChanges(v: unknown): SelfChange[] {
  if (!Array.isArray(v)) return [];
  const out: SelfChange[] = [];
  for (const c of v.slice(0, 5)) {
    const what = typeof c?.what === "string" ? c.what.trim().slice(0, 300) : "";
    if (
      what &&
      (TRIGGERS as readonly string[]).includes(c.trigger) &&
      (BASES as readonly string[]).includes(c.basis)
    )
      out.push({ what, trigger: c.trigger, basis: c.basis });
  }
  return out;
}

/** 対話で頭が取った立場。新しいものを先頭に、20 件まで残す */
export function addStances(
  prev: { at: string; text: string }[] | undefined,
  v: unknown,
  now: Date,
): { at: string; text: string }[] {
  const fresh = (Array.isArray(v) ? v : [])
    .filter((x): x is string => typeof x === "string" && x.trim() !== "")
    .slice(0, 3)
    .map((text) => ({
      at: now.toISOString(),
      text: text.trim().slice(0, 300),
    }));
  return [...fresh, ...(prev ?? [])].slice(0, 20);
}

/** 抱えている問いが多すぎたら、点の低いものから手放す */
export function trimOpenQuestions(
  qs: Question[],
  cfg: Pick<Config, "maxOpenQuestions">,
): Question[] {
  // 次の一歩に書かれている問いは手放さない(点数が低くても、頭が歩くと約束したもの)
  const open = qs
    .filter((q) => q.status === "open")
    .sort(
      (a, b) =>
        Number(Boolean(b.promised)) - Number(Boolean(a.promised)) ||
        score(b) - score(a),
    );
  const drop = new Set(open.slice(cfg.maxOpenQuestions).map((q) => q.id));
  if (drop.size === 0) return qs;
  return qs.map((q) => (drop.has(q.id) ? { ...q, status: "dropped" } : q));
}

export const SELF_MAX = 4000;

/** 自己記述・持ち主の地図の書き直し。空や長すぎるものは受け取らない */
export function acceptSelf(text: unknown, max = SELF_MAX): string | undefined {
  if (typeof text !== "string") return undefined;
  const s = text.trim();
  if (s.length < 20 || s.length > max) return undefined;
  return `${s}\n`;
}

/** この 1 歩で使ってよい額。0 なら歩かない */
export function allowance(b: Budget, cfg: Pick<Config, "budget">): number {
  return Math.max(
    0,
    Math.min(cfg.budget.stepUsd, cfg.budget.dailyUsd - b.spentUsd),
  );
}

/** 次のローカル時刻 0 時(予算が戻る時刻) */
export function nextMidnight(now: Date): Date {
  const d = new Date(now);
  d.setHours(24, 0, 0, 0);
  return d;
}

const normTitle = (t: string) =>
  t.normalize("NFKC").replace(/\s+/g, "").toLowerCase();

/**
 * 内省で出た改善案を受け取る。1 回 3 件まで、長さを切り、同じ題の案(未処理)は数を足すだけにする。
 * 見送った案と同じ題がまた出たら、もう一度開く(また困っているので)
 */
export function acceptProposals(
  raw: unknown,
  existing: Proposal[],
  now: Date,
): { proposals: Proposal[]; added: string[] } {
  const list = Array.isArray(raw) ? raw : [];
  const out = existing.map((p) => ({ ...p }));
  const added: string[] = [];
  for (const r of list.slice(0, 3) as Partial<
    Record<"title" | "why" | "idea", unknown>
  >[]) {
    if (typeof r?.title !== "string" || !r.title.trim()) continue;
    const title = r.title.trim().slice(0, 120);
    const why = String(r.why ?? "")
      .trim()
      .slice(0, 2000);
    const idea = String(r.idea ?? "")
      .trim()
      .slice(0, 2000);
    const same = out.find(
      (p) => normTitle(p.title) === normTitle(title) && p.status !== "filed",
    );
    if (same) {
      same.count += 1;
      same.lastAt = now.toISOString();
      if (same.status === "dismissed") same.status = "open";
      if (why) same.why = why;
      if (idea) same.idea = idea;
      continue;
    }
    out.push({
      id: newId(),
      title,
      why,
      idea,
      status: "open",
      count: 1,
      createdAt: now.toISOString(),
      lastAt: now.toISOString(),
    });
    added.push(title);
  }
  return { proposals: out, added };
}

/** 内省の「次の一歩」。3 件まで、1 件 300 字まで */
export function acceptIntentions(raw: unknown): string[] {
  if (!Array.isArray(raw)) return [];
  return raw
    .filter((x): x is string => typeof x === "string" && x.trim() !== "")
    .slice(0, 3)
    .map((x) => x.trim().slice(0, 300));
}

/** 探した場所。1 歩 10 件まで、1 件 200 字まで */
const DEPTHS = ["abstract", "full", "methods", "none"] as const;
const DEPTH_LABEL: Record<(typeof DEPTHS)[number], string> = {
  abstract: "要旨だけ",
  full: "本文",
  methods: "方法の節まで",
  none: "読めなかった",
};
/** 「無い」「分けられない」のような、資料に無いと言い切る言い方 */
const ABSENCE =
  /無い|書かれていない|見当たらない|示されていない|分けられない|報告されていない|載っていない|触れていない/;

/**
 * 出典ごとに読めた深さを、ノートの末尾に付ける節にする。要旨だけ・読めなかった出典があるのに、本文で
 * 「無い」と言い切っていたら注意書きを添える(Ashi の改善案、2026-10-05。「論文の設計の限界」と
 * 「読めなかっただけ」を後から区別できなかった)
 */
export function readDepthSection(
  raw: unknown,
  findings: string,
): { text: string; shallow: number } {
  if (!Array.isArray(raw)) return { text: "", shallow: 0 };
  const rows = raw
    .filter(
      (x): x is { source: string; depth: (typeof DEPTHS)[number] } =>
        typeof x?.source === "string" &&
        x.source.trim() !== "" &&
        DEPTHS.includes(x?.depth),
    )
    .slice(0, 12);
  if (rows.length === 0) return { text: "", shallow: 0 };
  const shallow = rows.filter(
    (r) => r.depth === "abstract" || r.depth === "none",
  ).length;
  const warn =
    shallow > 0 && ABSENCE.test(findings)
      ? "\n\n> 足の注意: 要旨だけ・読めなかった出典がある。本文の「無い」「分けられない」は、読めた範囲での話かもしれない。"
      : "";
  return {
    text: `\n## 読めた深さ\n\n${rows.map((r) => `- ${DEPTH_LABEL[r.depth]}: ${r.source.trim().slice(0, 200)}`).join("\n")}${warn}\n`,
    shallow,
  };
}

export function acceptSearched(raw: unknown): string[] {
  if (!Array.isArray(raw)) return [];
  return raw
    .filter((x): x is string => typeof x === "string" && x.trim() !== "")
    .slice(0, 10)
    .map((x) => x.trim().slice(0, 200));
}

const BRIDGES_MAX = 30;

/** 橋の候補を足す。1 回 3 件まで、同じ見方は重ねず、古いものから捨てて 30 件に保つ */
export function addBridgeIdeas(
  store: Store,
  raw: unknown,
  fromNoteId: string | undefined,
  now: Date,
): void {
  if (!Array.isArray(raw) || raw.length === 0) return;
  const list = store.bridgeIdeas();
  const seen = new Set(list.map((b) => normTitle(b.idea)));
  for (const r of raw.slice(0, 3) as Partial<
    Record<"to_theme" | "idea", unknown>
  >[]) {
    if (typeof r?.idea !== "string" || !r.idea.trim()) continue;
    const idea = r.idea.trim().slice(0, 400);
    if (seen.has(normTitle(idea))) continue;
    seen.add(normTitle(idea));
    list.push({
      id: newId(),
      fromNoteId,
      toTheme: normalizeTheme(r.to_theme),
      idea,
      createdAt: now.toISOString(),
    });
  }
  store.saveBridgeIdeas(list.slice(-BRIDGES_MAX));
}

/** 持ち主の X のハンドル(足跡に登録した X のアカウント)。X で持ち主と話したかの判定に使う */
export function ownerHandles(cfg: Pick<Config, "feeds">): string[] {
  return cfg.feeds
    .filter((f) => f.kind === "x")
    .map((f) => f.target.replace(/^@/, ""));
}
