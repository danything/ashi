import { lookup } from "node:dns/promises";
import { isIP } from "node:net";

import type { Config } from "../config.ts";
import type { Tool } from "../head/head.ts";
import { localStamp, type Note, type Store } from "../state.ts";
import { bigrams, jaccard } from "./guard.ts";
import {
  SHEET_MAX_BYTES,
  type SheetKind,
  sheetKind,
  sheetToText,
} from "./sheets.ts";

/**
 * 頭に渡す道具。どれも読むだけで、外の世界にも状態ディレクトリにも書き込まない。
 * 書き込む道具はここに足さないこと(読み取り専用の制約。walk.ts は readOnly でない道具を渡さない)。
 */

/** IPv6 の 16 バイト(:: と末尾の v4 の表記を開く)。読めなければ undefined */
function v6Bytes(s: string): number[] | undefined {
  let t = s.split("%")[0] ?? "";
  const dotted = t.match(/^(.*:)(\d+)\.(\d+)\.(\d+)\.(\d+)$/);
  if (dotted) {
    const [a, b, c, d] = dotted.slice(2).map(Number) as [
      number,
      number,
      number,
      number,
    ];
    t = `${dotted[1]}${((a << 8) | b).toString(16)}:${((c << 8) | d).toString(16)}`;
  }
  const halves = t.split("::");
  if (halves.length > 2) return undefined;
  const part = (x: string | undefined) => (x ? x.split(":") : []);
  const head = part(halves[0]);
  const tail = part(halves[1]);
  const fill = 8 - head.length - tail.length;
  if (halves.length === 1 ? fill !== 0 : fill < 0) return undefined;
  const groups = [...head, ...Array<string>(fill).fill("0"), ...tail];
  const out: number[] = [];
  for (const g of groups) {
    if (!/^[0-9a-f]{1,4}$/.test(g)) return undefined;
    const n = parseInt(g, 16);
    out.push(n >> 8, n & 255);
  }
  return out;
}

/** 手元のネットワークや自分自身を覗かせない */
export function isPrivateAddress(ip: string): boolean {
  const v = isIP(ip);
  if (v === 4) {
    const [a = 0, b = 0] = ip.split(".").map(Number);
    return (
      a === 0 ||
      a === 10 ||
      a === 127 ||
      (a === 100 && b >= 64 && b <= 127) ||
      (a === 169 && b === 254) ||
      (a === 172 && b >= 16 && b <= 31) ||
      (a === 192 && b === 168) ||
      (a === 198 && (b === 18 || b === 19)) ||
      a >= 224
    );
  }
  if (v === 6) {
    const s = ip.toLowerCase();
    // IPv4 を包んだ形は中の v4 で判定する
    const mapped = s.match(/^::ffff:(\d+\.\d+\.\d+\.\d+)$/);
    if (mapped?.[1]) return isPrivateAddress(mapped[1]);
    // URL は [::ffff:127.0.0.1] を [::ffff:7f00:1] に書き換えるので、16 進の形も中の v4 で見る
    const hex = s.match(/^::ffff:([0-9a-f]{1,4}):([0-9a-f]{1,4})$/);
    if (hex?.[1] && hex[2]) {
      const hi = parseInt(hex[1], 16);
      const lo = parseInt(hex[2], 16);
      return isPrivateAddress(`${hi >> 8}.${hi & 255}.${lo >> 8}.${lo & 255}`);
    }
    // NAT64(64:ff9b::/96 と手元用の 64:ff9b:1::/48)と 6to4(2002::/16)は中の v4 で見る
    const b = v6Bytes(s);
    if (b) {
      const v4 = (at: number) => b.slice(at, at + 4).join(".");
      if (b[0] === 0 && b[1] === 0x64 && b[2] === 0xff && b[3] === 0x9b)
        return (b[4] === 0 && b[5] === 1) || isPrivateAddress(v4(12));
      if (b[0] === 0x20 && b[1] === 0x02) return isPrivateAddress(v4(2));
      // ::/96(:: と ::1 を含む)
      if (b.slice(0, 12).every((x) => x === 0)) return isPrivateAddress(v4(12));
      // fec0::/10(古いサイトローカル)
      if (b[0] === 0xfe && ((b[1] ?? 0) & 0xc0) === 0xc0) return true;
    }
    return (
      s === "::" ||
      s === "::1" ||
      s.startsWith("fc") ||
      s.startsWith("fd") ||
      s.startsWith("fe8") ||
      s.startsWith("fe9") ||
      s.startsWith("fea") ||
      s.startsWith("feb") ||
      s.startsWith("ff")
    );
  }
  return true;
}

function trustedUrl(raw: string): URL {
  const url = new URL(raw);
  if (url.protocol !== "http:" && url.protocol !== "https:")
    throw new Error("http と https だけ読める");
  return url;
}

/** ガードレールで止めた(プライベートアドレス) */
export class PrivateNetworkError extends Error {}

type Resolve = (host: string) => Promise<string[]>;

const resolveAll: Resolve = async (host) =>
  (await lookup(host, { all: true })).map((a) => a.address);

/** URL が外の公開された http(s) を指しているか。駄目なら理由を投げる */
export async function assertPublicUrl(
  raw: string,
  resolve: Resolve = resolveAll,
): Promise<URL> {
  let url: URL;
  try {
    url = new URL(raw);
  } catch {
    throw new Error(`URL として読めない: ${raw}`);
  }
  if (url.protocol !== "http:" && url.protocol !== "https:")
    throw new Error("http と https だけ読める");
  if (url.username || url.password)
    throw new Error("認証情報の付いた URL は読まない");
  const host = url.hostname.replace(/^\[|\]$/g, "");
  const addrs = isIP(host) ? [host] : await resolve(host);
  if (addrs.length === 0 || addrs.some(isPrivateAddress))
    throw new PrivateNetworkError(`手元のネットワークは読まない: ${host}`);
  return url;
}

/** 中身ごと落とす要素。閉じずに終わるものは最後まで落とす */
const DROPPED_BLOCK = /<(script|style|noscript|svg)\b[\s\S]*?(?:<\/\1\s*>|$)/gi;
/** タグ。HTML の生の `<` は必ずタグの始まりなので、閉じずに終わるものも落とす */
const TAG = /<[^>]*(?:>|$)/g;

/**
 * 変わらなくなるまで消す。一度だけだと `<scr<script>ipt>` のように、
 * 消したあとの継ぎ目に新しいタグができることがある
 */
function removeUntilStable(text: string, pattern: RegExp): string {
  let out = text;
  let previous: string;
  do {
    previous = out;
    out = out.replace(pattern, "");
  } while (out !== previous);
  return out;
}

/** HTML から本文らしい文字だけを残す(雑でよい。読むのは頭) */
export function htmlToText(html: string): string {
  const withoutBlocks = removeUntilStable(html, DROPPED_BLOCK);
  const breaks = withoutBlocks.replace(
    /<br\s*\/?>|<\/(p|div|li|h[1-6]|tr)>/gi,
    "\n",
  );
  return removeUntilStable(breaks, TAG)
    .replace(/&nbsp;/g, " ")
    .replace(/&lt;/g, "<")
    .replace(/&gt;/g, ">")
    .replace(/&quot;/g, '"')
    .replace(/&#39;/g, "'")
    .replace(/&amp;/g, "&")
    .replace(/[ \t]+/g, " ")
    .replace(/\n\s*\n+/g, "\n\n")
    .trim();
}

export interface GetDeps {
  fetch?: typeof fetch;
  resolve?: Resolve;
}

export interface GetResult {
  status: number;
  url: URL;
  type: string;
  body: string;
  /** PDF のときだけ中身のバイト列(文字にするのは pdfToText) */
  pdf?: Uint8Array;
  /** xlsx・ods のときだけ中身のバイト列(要約にするのは legs/sheets.ts の sheetToText) */
  sheet?: { kind: SheetKind; bytes: Uint8Array };
}

/** PDF は大きいので、文字の上限とは別に持つ */
const PDF_MAX_BYTES = 30_000_000;

const isPdf = (type: string, url: URL) =>
  /pdf/.test(type) ||
  (/octet-stream/.test(type) && /\.pdf$/i.test(url.pathname));

/** PDF の文字を取り出す(unpdf。読み込みは PDF を読むときだけ) */
export async function pdfToText(bytes: Uint8Array): Promise<string> {
  const { extractText, getDocumentProxy } = await import("unpdf");
  const doc = await getDocumentProxy(bytes);
  const { totalPages, text } = await extractText(doc, { mergePages: true });
  return `(PDF ${totalPages} ページ)\n\n${text}`;
}

/**
 * 公開された先を GET で読む。足が外を読むのは全部ここを通す(頭の fetch_url も、持ち主の足跡の巡回も)。
 * 転送先も 1 回ずつ確かめる(公開の URL から手元へ飛ばされないように)。文字でないものは読まない
 */
export async function safeGet(
  raw: string,
  cfg: Pick<Config, "fetch">,
  deps: GetDeps = {},
  headers: Record<string, string> = {},
  /**
   * 人が環境変数で決めた宛先(クラスタの中の Forgejo など)。プライベートアドレスでも読むが、
   * 転送は追わない(鍵を付けたまま別の先へ飛ばされないように)。頭が選んだ URL には使わない
   */
  trusted = false,
): Promise<GetResult> {
  const doFetch = deps.fetch ?? fetch;
  let url = trusted
    ? trustedUrl(raw)
    : await assertPublicUrl(raw, deps.resolve);
  // 鍵(authorization)は最初の先(scheme・host・port)にだけ送る。転送で別の先へ移ったら外す
  // (https から http への転送で、鍵が平文で流れないように)
  const origin = url.origin;
  for (let hop = 0; hop <= 5; hop++) {
    const res = await doFetch(url, {
      method: "GET",
      redirect: "manual",
      headers: {
        "user-agent": "ashi (+https://github.com/danything/ashi)",
        accept:
          "text/*, application/json, application/xml, application/pdf, application/vnd.openxmlformats-officedocument.spreadsheetml.sheet, */*;q=0.5",
        ...(url.origin === origin
          ? headers
          : Object.fromEntries(
              Object.entries(headers).filter(
                ([k]) => k.toLowerCase() !== "authorization",
              ),
            )),
      },
      signal: AbortSignal.timeout(cfg.fetch.timeoutMs),
    });
    const loc = res.headers.get("location");
    if (res.status >= 300 && res.status < 400 && loc) {
      if (trusted)
        throw new Error(`${url.host} が別の先へ転送した(${res.status})`);
      url = await assertPublicUrl(new URL(loc, url).toString(), deps.resolve);
      continue;
    }
    const type = res.headers.get("content-type") ?? "";
    // 表計算のファイル(xlsx・ods)はバイト列のまま。上限はここと sheetToText で見る
    const kind = sheetKind(type, url);
    if (kind === "xlsx" || kind === "ods") {
      const bytes = new Uint8Array(await res.arrayBuffer());
      if (bytes.byteLength > SHEET_MAX_BYTES)
        return { status: res.status, url, type, body: "" };
      return {
        status: res.status,
        url,
        type,
        body: "",
        sheet: { kind, bytes },
      };
    }
    if (isPdf(type, url)) {
      const pdf = new Uint8Array(await res.arrayBuffer());
      if (pdf.byteLength > PDF_MAX_BYTES)
        return { status: res.status, url, type, body: "" };
      return { status: res.status, url, type, body: "", pdf };
    }
    if (!/text|json|xml/.test(type)) {
      return { status: res.status, url, type, body: "" };
    }
    const buf = new Uint8Array(await res.arrayBuffer()).slice(
      0,
      cfg.fetch.maxBytes,
    );
    return {
      status: res.status,
      url,
      type,
      body: new TextDecoder().decode(buf),
    };
  }
  throw new Error("転送が多すぎる");
}

/** ロボットを締め出す論文の共有サイト。弾かれても「弾かれたこと」に積まない */
export const WALLED = /(^|\.)(researchgate\.net|academia\.edu)$/;

/** fetch_url の結果を足に知らせる口(弾かれたら持ち主に知らせ、通ったら片づける) */
export interface FetchWatch {
  blocked(host: string, status: number | "private"): void;
  ok(host: string): void;
  /** 401・403。持ち主に知らせず、記録だけ残す */
  denied?(host: string, status: number): void;
}

export function fetchUrlTool(
  cfg: Pick<Config, "fetch">,
  deps: GetDeps = {},
  watch?: FetchWatch,
): Tool {
  return {
    name: "fetch_url",
    description:
      "公開されている web ページや PDF を GET で読み、本文の文字を返す。表計算のファイル(xlsx・ods・csv)は、シートごとに列名・先頭の行・列ごとの件数と平均の要約にして返す。POST やフォームの送信はできない。長いページは途中で切れる。",
    inputSchema: {
      type: "object",
      properties: { url: { type: "string", description: "http(s) の URL" } },
      required: ["url"],
      additionalProperties: false,
    },
    readOnly: true,
    async run(input) {
      const raw = String((input as { url?: unknown }).url ?? "");
      let r: GetResult;
      try {
        r = await safeGet(raw, cfg, deps);
      } catch (e) {
        if (e instanceof PrivateNetworkError) watch?.blocked("", "private");
        throw e;
      }
      // 論文の共有サイトは、ロボットにはいつも 403 を返し、Wayback にも写しがほとんど無い。持ち主にも
      // 手の打ちようが無いので「弾かれた」に積まず、公開版を探す道に戻す(2026-10-18 の researchgate が
      // 片づかないまま残った)
      if (r.status >= 400 && WALLED.test(r.url.hostname))
        return `${r.status} ${r.url}\n\n(${r.url.hostname} はロボットに読ませない。論文なら、題か DOI で find_papers を引いて公開版(PMC・リポジトリ・著者版)を read_paper で読む)`;
      // ログインや締め出しの 401・403 も、持ち主には手の打ちようが無い(Ashi はログインしない)ので、
      // 「弾かれたこと」に積まずに別の道を示す。出版社のページ(ScienceDirect・Cell など)が積もり続け、
      // 片づかないまま残っていた(2026-10-24)
      if (r.status === 401 || r.status === 403) {
        watch?.denied?.(r.url.hostname, r.status);
        return `${r.status} ${r.url}\n\n(${r.url.hostname} に締め出された。論文なら find_papers で公開版を探して read_paper で読む。それ以外のページは archived_copy で Wayback の写しを探す)\n\n${(r.body ? (/html/.test(r.type) ? htmlToText(r.body) : r.body) : "").slice(0, 2000)}`;
      }
      if (r.status >= 400) watch?.blocked(r.url.hostname, r.status);
      else watch?.ok(r.url.hostname);
      if (r.pdf)
        return `${r.status} ${r.url}\n\n${(await pdfToText(r.pdf)).slice(0, cfg.fetch.maxBytes)}`;
      // 表計算のファイルは、列のある表の要約にする(1 行に詰まった文字列では集計できなかった)
      if (r.sheet)
        return `${r.status} ${r.url}\n\n${await sheetToText(r.sheet.kind, r.sheet.bytes)}`;
      if (r.body && sheetKind(r.type, r.url) === "csv")
        return `${r.status} ${r.url}\n\n${await sheetToText("csv", r.body)}\n\n## 元の文字(先頭)\n${r.body.slice(0, 4000)}`;
      if (!r.body) return `(${r.status} ${r.type}: 文字ではないので読まない)`;
      const text = /html/.test(r.type) ? htmlToText(r.body) : r.body;
      return `${r.status} ${r.url}\n\n${text}`;
    },
  };
}

/** これまでに書いたノートを読む道具。状態ディレクトリは読むだけ */
/**
 * ノートを語で探す。蓄積が増えると頭に見せる最近のノート(10 件)から外れる分が増えるので、
 * 頭が自分で古いノートを引けるようにする(2026-09-25)。
 * 語は空白・読点で区切り、当たった語の数で並べる(題・要約・テーマは本文の 3 倍)。
 * 語が 1 つも丸ごと当たらないときのために、文字の近さ(bigram)も少し足す。件数が数千になったらベクトル検索に替える
 */
export function searchNotes(store: Store, query: string, limit = 10): Note[] {
  const terms = query
    .toLowerCase()
    .split(/[\s、,。]+/)
    .filter((t) => t.length > 0);
  if (!terms.length) return [];
  const qg = bigrams(query);
  return store
    .notes()
    .map((n) => {
      const head = [n.title, n.summary, n.theme].join(" ").toLowerCase();
      const body = (store.noteBody(n.id) ?? "").toLowerCase();
      let score = 0;
      for (const t of terms) {
        if (head.includes(t)) score += 3;
        else if (body.includes(t)) score += 1;
      }
      score += jaccard(qg, bigrams(`${n.title} ${n.summary}`)) * 2;
      return { n, score };
    })
    .filter((x) => x.score >= 1)
    .sort(
      (a, b) => b.score - a.score || b.n.createdAt.localeCompare(a.n.createdAt),
    )
    .slice(0, limit)
    .map((x) => x.n);
}

export function noteTools(store: Store): Tool[] {
  return [
    {
      name: "search_notes",
      description:
        "これまでに書いた知識のノートを探す。語を空白で区切って並べると、多く当たるもの・題と要約に当たるものほど上に出る。古いノートにも届く(最近のノートの一覧に出るのは 10 件だけ)。id・日付・テーマ・題・要約を返す。本文は id で読む。",
      inputSchema: {
        type: "object",
        properties: {
          query: {
            type: "string",
            description: "語を空白で区切って(例: 稼働表 偽装請負 裁判例)",
          },
        },
        required: ["query"],
        additionalProperties: false,
      },
      readOnly: true,
      async run(input) {
        const q = String((input as { query?: unknown }).query ?? "").trim();
        if (!q) return "語が空";
        const hits = searchNotes(store, q);
        return hits.length
          ? hits
              .map(
                (n) =>
                  `[${n.id}] ${localStamp(n.createdAt).slice(0, 10)} (${n.theme}) ${n.title}\n  ${n.summary.slice(0, 160)}`,
              )
              .join("\n")
          : "見つからない";
      },
    },
    {
      name: "read_note",
      description: "ノートの本文を id で読む。",
      inputSchema: {
        type: "object",
        properties: { id: { type: "string" } },
        required: ["id"],
        additionalProperties: false,
      },
      readOnly: true,
      async run(input) {
        const id = String((input as { id?: unknown }).id ?? "");
        return store.noteBody(id) ?? `${id} というノートは無い`;
      },
    },
  ];
}
