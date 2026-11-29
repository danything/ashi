import type { Store } from "../state.ts";

/**
 * 持ち主と話すときの言い回しの台帳とリンタ。
 *
 * 持ち主に「Claude っぽい言い回しを減らせないか」と聞かれ(2026-10-09)、Ashi が自分の癖を挙げた:
 * 冒頭で相手を持ち上げる・「言いにくいことですが」のクッション・「聞かせてください」で毎回締める・
 * 文末が「〜と思います」「〜かもしれません」に寄る・会話なのに見出しと太字で報告書の形になる。
 * プロンプトで「〜するな」と書くより確実に効くよう、足が返す前に数え、超えたら 1 回だけ書き直させる。
 * 何が「Claude っぽい」かは持ち主が決める(台帳は持ち主の指摘から育つ。足は中身を決めない)
 */

export interface PhraseEntry {
  text: string;
  /** owner: 持ち主が会話で指摘した / seed: Ashi が自分で挙げた最初の一覧 / edit: 設定の画面で書いた */
  from: "owner" | "seed" | "edit";
  at: string;
  /**
   * 訳調: 英語に元の形がある(That's an important point → 大事な点です)/ 口ぐせ: 日本語の中の
   * アシスタントの振る舞い(急がなくて大丈夫)。原因で効く直し方が違う(Ashi の改善案、2026-10-10)。分からなければ無し
   */
  kind?: PhraseKind;
}

export type PhraseKind = "訳調" | "口ぐせ";
const KINDS: PhraseKind[] = ["訳調", "口ぐせ"];

/** 最初の台帳。2026-10-09 に Ashi が自分の返事を見返して挙げた言い回し */
export const SEED_PHRASES = [
  "大事な",
  "筋が通って",
  "正確に言って",
  "言いにくいことですが",
  "聞かせてください",
  "急がなくて大丈夫",
  "先に断っておきます",
  "ここから先は私の推測です",
];

const MAX_PHRASES = 100;

/** 台帳。無ければ最初の一覧 */
export function phraseLedger(store: Store): PhraseEntry[] {
  const saved = store.phrases();
  if (saved) return saved;
  return SEED_PHRASES.map((text) => ({
    text,
    from: "seed" as const,
    at: "2026-10-09T00:00:00.000Z",
  }));
}

/** 持ち主が指摘した言い回しを台帳に足す(同じものは重ねない) */
export function addPhrases(
  store: Store,
  raw: unknown,
  from: PhraseEntry["from"],
  now: Date,
): string[] {
  if (!Array.isArray(raw)) return [];
  const ledger = phraseLedger(store);
  const known = new Set(ledger.map((p) => p.text));
  const added: string[] = [];
  for (const x of raw.slice(0, 10)) {
    // 語句だけでも、{ text, kind } でもよい
    const t =
      typeof x === "string" ? x : typeof x?.text === "string" ? x.text : "";
    const kind = KINDS.find((k) => k === x?.kind);
    const text = t.trim().slice(0, 40);
    if (text.length < 2 || known.has(text)) continue;
    known.add(text);
    added.push(text);
    ledger.push({
      text,
      from,
      at: now.toISOString(),
      ...(kind ? { kind } : {}),
    });
  }
  if (added.length) store.savePhrases(ledger.slice(-MAX_PHRASES));
  return added;
}

/**
 * 総称・全称・確度の語。Ashi が自分の誤り 10 件を分けたら、9 件がこれらの語で支えの範囲を越えた部分
 * だった(「プロは」「回ごとに」「保証がある」。Ashi の改善案、2026-10-10)。精度は低くてよい。
 * 主語が総称の文(「〜は〜する」)は規則では拾えないので、拾うのは語だけ
 */
export const SWEEPING =
  /必ず|絶対|すべて|全て|全部|どれも|誰でも|誰もが|いつも|常に|決して|保証|例外なく|100\s*%|100%|みんな|普遍|どんな[^。]{0,8}も/;

/** 外に出す発言から、総称・全称・確度の語を含む文を拾う(1 回 8 文まで) */
export function sweepingSentences(texts: string[]): string[] {
  const out: string[] = [];
  for (const t of texts)
    for (const s of sentences(t))
      if (SWEEPING.test(s) && !out.includes(s)) out.push(s.slice(0, 200));
  return out.slice(0, 8);
}

/** 持ち込みを見る文字の並びの長さ */
export const CARRY_N = 8;

/**
 * 返事に、前の文章(自己記述・直前のよそ者との会話の自分の返事)と同じ文字の並び(CARRY_N 字、漢字か
 * カタカナを 2 字以上含むもの)が出たら拾う。最初の返事の型の言葉しか数えておらず、二つ目以降の返事や、
 * 前の会話の言い回しの持ち込みに気づけなかった(Ashi の改善案、2026-10-12)。1 つの返事と出どころの組で 1 つ、
 * 全部で 10 まで
 */
export function carriedPhrases(
  replies: string[],
  sources: { label: string; text: string }[],
): { reply: number; phrase: string; from: string }[] {
  const strong = (g: string) =>
    (g.match(/[一-鿿゠-ヿ]/g) ?? []).length >= 2 &&
    !/[\s。、!?!?「」()()]/.test(g);
  const grams = sources.map((s) => {
    const set = new Set<string>();
    for (let i = 0; i + CARRY_N <= s.text.length; i++) {
      const g = s.text.slice(i, i + CARRY_N);
      if (strong(g)) set.add(g);
    }
    return { label: s.label, set };
  });
  const out: { reply: number; phrase: string; from: string }[] = [];
  replies.forEach((r, i) => {
    for (const g of grams) {
      for (let k = 0; k + CARRY_N <= r.length; k++) {
        const piece = r.slice(k, k + CARRY_N);
        if (!g.set.has(piece)) continue;
        out.push({ reply: i + 1, phrase: piece, from: g.label });
        break;
      }
    }
  });
  return out.slice(0, 10);
}

/** 文の冒頭として比べる字数 */
export const OPENING_N = 15;
/** 冒頭と自己記述の行が、漢字・カタカナを含む 2 字の組でこの割合以上重なったら拾う */
export const NEAR_OPENING = 0.5;

/** 漢字かカタカナを含む 2 字の組(ひらがなだけの組は、言い回しの手がかりにならないので数えない) */
const strongBigrams = (t: string) => {
  const s = t.replace(/[\s。、,.!?!?「」『』()()・\-*]/g, "");
  const out = new Set<string>();
  for (let i = 0; i + 2 <= s.length; i++) {
    const g = s.slice(i, i + 2);
    if (/[一-鿿゠-ヿ]/.test(g)) out.add(g);
  }
  return out;
};

/**
 * 返事の文の冒頭(OPENING_N 字)が、自己記述の行と文字の組で近いものを拾う。carriedPhrases は
 * CARRY_N 字の完全一致だけで、言い回しを変えて冒頭に貼り付いた規則の文(「二択のまま答える」と
 * 「二択で答えるなら」)を拾えなかった(0d80a74d、Ashi の改善案、2026-11-13)。近さは、漢字・カタカナを
 * 含む 2 字の組の重なり(少ない側で割る)が NEAR_OPENING 以上で、重なりが 2 組以上。返事の最初の文なら
 * lead を付ける。足は近さを測るだけで、型の持ち込みかどうかは頭が読み分ける。閾値は作った例で決めた
 * もので、本番の精度は分からない。1 つの返事と自己記述の行の組で 1 つ、全部で 10 まで
 */
export function nearOpenings(
  replies: string[],
  self: string,
): { reply: number; sentence: string; line: string; lead: boolean }[] {
  // 行を文に割って比べる(行ごとだと、長い行の他の文の組で割られて近さが薄まった)
  const lines = self
    .split("\n")
    .map((l) => l.replace(/^[\s\-*・#\d.)]+/, "").trim())
    .flatMap((l) => l.split(/(?<=[。!?!?])/).map((x) => x.trim()))
    .filter((l) => l.length >= 6)
    .map((l) => ({ l, g: strongBigrams(l.slice(0, 40)) }))
    .filter((x) => x.g.size >= 2);
  const out: {
    reply: number;
    sentence: string;
    line: string;
    lead: boolean;
  }[] = [];
  replies.forEach((r, i) => {
    const seen = new Set<string>();
    sentences(r).forEach((s, k) => {
      const g = strongBigrams(s.slice(0, OPENING_N));
      if (g.size < 2) return;
      for (const x of lines) {
        if (seen.has(x.l)) continue;
        let shared = 0;
        for (const b of g) if (x.g.has(b)) shared++;
        if (
          shared >= 2 &&
          shared / Math.min(g.size, x.g.size) >= NEAR_OPENING
        ) {
          seen.add(x.l);
          out.push({
            reply: i + 1,
            sentence: s.slice(0, 60),
            line: x.l.slice(0, 60),
            lead: k === 0,
          });
        }
      }
    });
  });
  return out.slice(0, 10);
}

/** 文に分ける(句点・感嘆・問い・改行) */
const sentences = (t: string) =>
  t
    .split(/(?<=[。!?!?])|\n/)
    .map((x) => x.trim())
    .filter((x) => x.length > 0 && !/^[-*・\d.)(]+$/.test(x));

const HEDGE = /(?:と思います|かもしれません|でしょう|気がします)[。!?!?]*$/;
const ASKS = /(?:[??]|ください[。!]?)\s*$/;

/** 文末がぼかしの文がこの割合以上なら書き直す(5 文以上のとき) */
export const HEDGE_SHARE = 0.4;
/** 質問で終わる返事がこの回数続いたら書き直す(今回を含む) */
export const ASK_STREAK = 3;

/**
 * 返事を数える。当たったものを、書き直すときに頭に見せる文で返す。空なら直さない。
 * previous は直前までの返事(古い順)
 */
export function lintReply(
  reply: string,
  phrases: string[],
  previous: string[],
): string[] {
  const out: string[] = [];
  const ss = sentences(reply);
  // 「」の中は、言い回しそのものを話題にしている引用なので数えない(Ashi が癖を説明した返事まで
  // 書き直しに回していた。2026-10-10)
  const plain = unquote(reply);
  const first = unquote(ss[0] ?? "");
  const opening = phrases.filter((p) => first.includes(p));
  if (opening.length)
    out.push(
      `冒頭の文で、持ち主が Claude っぽいと言った言い回しを使っている(${opening.map((p) => `「${p}」`).join("")})`,
    );
  const uses = phrases
    .map((p) => ({ p, n: plain.split(p).length - 1 }))
    .filter((x) => x.n > 0);
  const total = uses.reduce((a, x) => a + x.n, 0);
  if (total > 2)
    out.push(
      `持ち主が Claude っぽいと言った言い回しを ${total} 回使っている(${uses.map((x) => `「${x.p}」${x.n}`).join("・")})`,
    );
  const hedged = ss.filter((x) => HEDGE.test(x)).length;
  if (ss.length >= 5 && hedged / ss.length >= HEDGE_SHARE)
    out.push(
      `文末が「〜と思います」「〜かもしれません」の文が ${hedged} / ${ss.length}。推測は文の中に「(推測)」と付け、文末は言い切る`,
    );
  const asks = (t: string) => ASKS.test(t.trim());
  const streak = [...previous.slice(-(ASK_STREAK - 1)), reply];
  if (streak.length >= ASK_STREAK && streak.every(asks))
    out.push(
      `質問や「〜ください」で終わる返事が ${ASK_STREAK} 回続いている。今回は質問で締めない`,
    );
  if (/^#{1,6}\s/m.test(reply)) out.push("見出しを使っている(会話は平文)");
  const bold = (reply.match(/\*\*[^*]+\*\*/g) ?? []).length;
  if (bold > 1) out.push(`太字が ${bold} か所(1 か所まで)`);
  // 訳調の印。相手を「あなた」と呼ぶ(you)、主語の「私は」(I)、抽象名詞で受ける言い方。持ち主の見立て
  // (違和感は英語の訳から来ている)と Ashi の改善案から(2026-10-10)
  const t = translationese(plain);
  if (t.anata >= ANATA_MAX)
    out.push(
      `相手を「あなた」と ${t.anata} 回呼んでいる。日本語の会話では呼ばずに済ませる`,
    );
  if (t.watashi >= WATASHI_MAX)
    out.push(`主語の「私は」が ${t.watashi} 回。日本語では省ける`);
  if (t.katachi >= KATACHI_MAX)
    out.push(
      `「〜という形です」「〜という線です」で受ける文が ${t.katachi}。中身を直接言う`,
    );
  return out;
}

/** 訳調の印の数 */
export const ANATA_MAX = 3;
export const WATASHI_MAX = 2;
export const KATACHI_MAX = 2;

export function translationese(t: string): {
  anata: number;
  watashi: number;
  katachi: number;
} {
  const n = (re: RegExp) => (t.match(re) ?? []).length;
  return {
    anata: n(/あなた/g),
    watashi: n(/(?:私|わたし)は/g),
    katachi: n(/という(?:形|線)(?:です|だ|になります)/g),
  };
}

/** 「」の中を空にする */
const unquote = (t: string) => t.replace(/「[^」]*」/g, "「」");

/** 返事 1 通の癖の数(前後を比べる物差し) */
export interface StyleCount {
  phrases: number;
  hedgeShare: number;
  asks: boolean;
  headings: number;
  bold: number;
  guess: number;
  anata: number;
  watashi: number;
  /**
   * 文の長さ・段落の長さの変動係数(標準偏差 ÷ 平均)と、読点の率(1 文字あたり)。人と LLM の日本語で
   * 実際に差が出たのは、名指しの言い回しより、長さのばらつきの小ささと読点の多さだった
   * (Ashi のノート 2a8edb39 と改善案、2026-10-12)
   */
  sentenceCv: number;
  paragraphCv: number;
  commaRate: number;
}

/** 変動係数。2 つ未満なら 0 */
const cv = (xs: number[]) => {
  if (xs.length < 2) return 0;
  const m = xs.reduce((a, x) => a + x, 0) / xs.length;
  if (!m) return 0;
  const v = xs.reduce((a, x) => a + (x - m) ** 2, 0) / xs.length;
  return Math.sqrt(v) / m;
};

export function countStyle(reply: string, phrases: string[]): StyleCount {
  const plain = unquote(reply);
  const ss = sentences(reply);
  const t = translationese(plain);
  return {
    phrases: phrases.reduce((a, p) => a + plain.split(p).length - 1, 0),
    hedgeShare: ss.length
      ? ss.filter((x) => HEDGE.test(x)).length / ss.length
      : 0,
    asks: ASKS.test(reply.trim()),
    headings: (reply.match(/^#{1,6}\s/gm) ?? []).length,
    bold: (reply.match(/\*\*[^*]+\*\*/g) ?? []).length,
    guess: (reply.match(/[((]推測[))]/g) ?? []).length,
    anata: t.anata,
    watashi: t.watashi,
    sentenceCv: cv(ss.map((x) => x.length)),
    paragraphCv: cv(
      reply
        .split(/\n\s*\n/)
        .map((x) => x.trim().length)
        .filter((n) => n > 0),
    ),
    commaRate: reply.length
      ? (reply.match(/[、,]/g) ?? []).length / reply.length
      : 0,
  };
}

/**
 * 返事の冒頭の文と締めの文(新しい順)。台帳の語句を禁じても、同じ働きの別の言い方(「筋が通って」→
 * 「理にかなって」)にすり抜けうるが、機械では見分けられない(Ashi の改善案、2026-10-10)。
 * 持ち上げ・クッション・締めの質問が出るのは冒頭と締めなので、そこだけ並べて持ち主が目で見て台帳に足す
 */
export function openingsAndClosings(
  chats: { at: string; reply: string }[],
  n = 20,
): { at: string; first: string; last: string }[] {
  return chats
    .filter((c) => c.at >= STYLE_SINCE)
    .sort((a, b) => b.at.localeCompare(a.at))
    .slice(0, n)
    .map((c) => {
      const ss = sentences(c.reply);
      return {
        at: c.at,
        first: (ss[0] ?? "").slice(0, 160),
        last: ss.length > 1 ? (ss.at(-1) ?? "").slice(0, 160) : "",
      };
    });
}

/** 話し方を直した日。これより前と後で返事の癖を比べる */
export const STYLE_SINCE = "2026-10-10T00:00:00.000Z";

/** 返事を前と後に分け、1 通あたりの平均を出す */
export function styleComparison(
  chats: { at: string; reply: string; draft?: string; rewritten?: boolean }[],
  phrases: string[],
  /** 持ち主の文章(渡された材料・ブログ)。基準線として同じ値を並べる */
  owner: string[] = [],
): {
  label: string;
  n: number;
  avg: Record<keyof StyleCount, number>;
  rewritten: number;
  lostInRewrite: number;
}[] {
  const groups = [
    { label: "直す前", xs: chats.filter((c) => c.at < STYLE_SINCE) },
    { label: "直した後", xs: chats.filter((c) => c.at >= STYLE_SINCE) },
    ...(owner.length
      ? [
          {
            label: "持ち主の文章",
            xs: owner.map((reply) => ({
              at: "",
              reply,
              rewritten: false,
              draft: undefined as string | undefined,
            })),
          },
        ]
      : []),
  ];
  return groups.map(({ label, xs }) => {
    const counts = xs.map((c) => countStyle(c.reply, phrases));
    const avg = {} as Record<keyof StyleCount, number>;
    for (const k of [
      "phrases",
      "hedgeShare",
      "asks",
      "headings",
      "bold",
      "guess",
      "anata",
      "watashi",
      "sentenceCv",
      "paragraphCv",
      "commaRate",
    ] as (keyof StyleCount)[])
      avg[k] = counts.length
        ? counts.reduce((a, c) => a + Number(c[k]), 0) / counts.length
        : 0;
    // 書き直しで (推測) の印やノートの ID が減ったもの(中身を変えるなと言っている)
    const marks = (t: string) =>
      (t.match(/[((]推測[))]/g) ?? []).length +
      (t.match(/\b[0-9a-f]{8}\b/g) ?? []).length;
    const lostInRewrite = xs.filter(
      (c) => c.rewritten && c.draft && marks(c.reply) < marks(c.draft),
    ).length;
    return {
      label,
      n: xs.length,
      avg,
      rewritten: xs.filter((c) => c.rewritten).length,
      lostInRewrite,
    };
  });
}
