import { describe, expect, test } from "bun:test";
import {
  existsSync,
  mkdirSync,
  mkdtempSync,
  readdirSync,
  readFileSync,
  writeFileSync,
} from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";

import { startStub } from "./helpers.ts";

// 歩みの E2E: 偽の Anthropic (SSE、答えは output_config.format.schema から決まった形に組む) を
// ANTHROPIC_BASE_URL で向け、ASHI_SEED でさいころを固定して `ashi step` を数回回す。状態ファイルと
// 頭への要求 (プロンプトの文字・答えの形) を、ID と時刻を揃えてから golden/walk.json と比べる。
// golden は Bun 版で書く (ASHI_E2E_UPDATE=1)。.NET 版はそれと 1 字も違わないこと。
//   ASHI_E2E_CLI="bun build/cli.js" ASHI_E2E_UPDATE=1 bun test dotnet/e2e/walk.test.ts   (Bun 版、先に bun run build)
//   ASHI_E2E_CMD=/app/Ashi bun test dotnet/e2e                                         (.NET 版。CLI も同じ実行ファイル)
const CLI = (process.env.ASHI_E2E_CLI ?? process.env.ASHI_E2E_CMD ?? "")
  .split(" ")
  .filter(Boolean);
const GOLDEN = join(import.meta.dir, "golden", "walk.json");
const STEPS = 5;

type Schema = {
  type?: string | string[];
  enum?: unknown[];
  anyOf?: Schema[];
  properties?: Record<string, Schema>;
  items?: Schema;
};

/** 答えの形から、決まった答えを組む。n は何回目の要求か (問いの文を毎回別にする) */
function answer(schema: Schema, name: string, n: number): unknown {
  if (schema.enum?.length) return schema.enum[0];
  if (schema.anyOf?.length) return answer(schema.anyOf[0], name, n);
  const type = Array.isArray(schema.type)
    ? schema.type.find((t) => t !== "null")
    : schema.type;
  switch (type) {
    case "object": {
      const o: Record<string, unknown> = {};
      for (const [k, v] of Object.entries(schema.properties ?? {}))
        o[k] = answer(v, k, n);
      return o;
    }
    case "array":
      return name === "new_questions" && schema.items
        ? [answer(schema.items, "question", n)]
        : [];
    case "number":
      return name === "tiredness"
        ? 0.2
        : name === "sleep_minutes"
          ? 30
          : name === "interest" ||
              name === "importance" ||
              name === "feasibility"
            ? 0.7
            : 0.5;
    case "integer":
      return 1;
    case "boolean":
      return false;
    case "string":
      switch (name) {
        case "text":
          return `偽の頭が ${n} 回目に出した問い。決まった形の答えで足の振る舞いを比べる`;
        case "theme":
          return `テーマ${n % 3}`;
        case "findings":
          return `本文 ${n}。偽の頭が書いたノートの中身で、書き損じとみなされない程度の長さの文章を置いておく。`;
        case "title":
          return `ノートの題 ${n}`;
        case "self":
          return `自己記述 ${n}。偽の頭が書いた。`;
        case "diary":
          return `日記 ${n}`;
        default:
          return `${name} ${n}`;
      }
    default:
      return null;
  }
}

/** Messages API のストリーム (SSE) で 1 つの答えを返す */
function sse(content: Record<string, unknown>[], stop: string): Response {
  const ev = (o: Record<string, unknown>) =>
    `event: ${o.type}\ndata: ${JSON.stringify(o)}\n\n`;
  let body = ev({
    type: "message_start",
    message: {
      id: "msg_e2e",
      type: "message",
      role: "assistant",
      model: "claude-opus-5-5",
      content: [],
      stop_reason: null,
      stop_sequence: null,
      usage: {
        input_tokens: 1000,
        cache_read_input_tokens: 0,
        cache_creation_input_tokens: 0,
        output_tokens: 1,
      },
    },
  });
  content.forEach((block, index) => {
    if (block.type === "text") {
      body += ev({
        type: "content_block_start",
        index,
        content_block: { type: "text", text: "" },
      });
      body += ev({
        type: "content_block_delta",
        index,
        delta: { type: "text_delta", text: block.text },
      });
    } else {
      body += ev({
        type: "content_block_start",
        index,
        content_block: { ...block, input: {} },
      });
      body += ev({
        type: "content_block_delta",
        index,
        delta: {
          type: "input_json_delta",
          partial_json: JSON.stringify(block.input),
        },
      });
    }
    body += ev({ type: "content_block_stop", index });
  });
  body += ev({
    type: "message_delta",
    delta: { stop_reason: stop, stop_sequence: null },
    usage: { output_tokens: 200 },
  });
  body += ev({ type: "message_stop" });
  return new Response(body, {
    headers: { "content-type": "text/event-stream" },
  });
}

/** キーを並べ替えた JSON (書き方の違いで項目の順が違っても比べられるように) */
function sorted(v: unknown): unknown {
  if (Array.isArray(v)) return v.map(sorted);
  if (v && typeof v === "object")
    return Object.fromEntries(
      Object.keys(v)
        .sort()
        .map((k) => [k, sorted((v as Record<string, unknown>)[k])]),
    );
  return v;
}

/** ID と時刻を揃える。ID は出てきた順に id1, id2, … */
function normalize(text: string): string {
  const ids = new Map<string, string>();
  return text
    .replace(/\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z/g, "<iso>")
    .replace(/\d{4}-\d{2}-\d{2} \d{2}:\d{2}/g, "<stamp>")
    .replace(/\d{2}-\d{2} \d{2}:\d{2}/g, "<md>")
    .replace(/\d{4}-\d{2}-\d{2}/g, "<day>")
    .replace(
      /\d{1,4}\/\d{1,2}\/\d{1,4},? \d{1,2}:\d{2}:\d{2}( [AP]M)?/g,
      "<local>",
    )
    .replace(/## \d{2}:\d{2}/g, "## <hm>")
    .replace(/\b[0-9a-f]{8}\b/g, (id) => {
      if (!ids.has(id)) ids.set(id, `id${ids.size + 1}`);
      return ids.get(id) as string;
    });
}

const json = (p: string) =>
  existsSync(p) ? JSON.parse(readFileSync(p, "utf8")) : null;
const jsonl = (p: string) =>
  existsSync(p)
    ? readFileSync(p, "utf8")
        .split("\n")
        .filter(Boolean)
        .map((l) => JSON.parse(l))
    : [];
const text = (p: string) => (existsSync(p) ? readFileSync(p, "utf8") : null);

describe.skipIf(!CLI.length)("E2E 歩み", () => {
  test(
    `偽の頭で ${STEPS} 歩。状態ファイルと頭への要求が Bun 版と同じ`,
    async () => {
      let n = 0;
      let toolRound = false;
      const stub = startStub(async (req, url) => {
        if (url.pathname !== "/v1/messages") return undefined;
        const body = (await req.json()) as {
          tools?: { name: string }[];
          output_config?: { format?: { schema?: Schema } };
        };
        n++;
        // 道具の往復を 1 回入れる (歩みの最初の頼みで、ノートを探させる)
        if (!toolRound && body.tools?.some((t) => t.name === "search_notes")) {
          toolRound = true;
          return sse(
            [
              {
                type: "tool_use",
                id: "toolu_e2e",
                name: "search_notes",
                input: { query: "問い" },
              },
            ],
            "tool_use",
          );
        }
        const schema = body.output_config?.format?.schema ?? {};
        return sse(
          [{ type: "text", text: JSON.stringify(answer(schema, "", n)) }],
          "end_turn",
        );
      });
      const home = mkdtempSync(join(tmpdir(), "ashi-e2e-walk-"));
      const env = {
        PATH: process.env.PATH ?? "",
        HOME: home,
        TZ: "Asia/Tokyo",
        ASHI_SEED: "20261220",
        ANTHROPIC_BASE_URL: stub.url,
        ANTHROPIC_API_KEY: "sk-ant-e2e",
      };
      const run = async (...args: string[]) => {
        const proc = Bun.spawn([...CLI, ...args, `--home=${home}`], {
          env,
          stdout: "pipe",
          stderr: "pipe",
        });
        const [out, err, code] = await Promise.all([
          new Response(proc.stdout).text(),
          new Response(proc.stderr).text(),
          proc.exited,
        ]);
        if (code !== 0) throw new Error(`${args.join(" ")}: ${code}\n${err}`);
        return out.trim();
      };
      try {
        const out: string[] = [];
        out.push(
          await run(
            "init",
            "人はなぜ道に迷うのか",
            "地図を読むのが得意な人と苦手な人は何が違うのか",
          ),
        );
        // 内省も通すため、内省の間を詰める
        const cfgPath = join(home, "ashi.json");
        writeFileSync(
          cfgPath,
          `${JSON.stringify({ ...json(cfgPath), reflectEvery: 2 }, null, "\t")}\n`,
        );
        for (let i = 0; i < STEPS; i++) out.push(await run("step"));

        const notes = (json(join(home, "notes.json")) ?? []) as {
          id: string;
        }[];
        const diaryDir = join(home, "diary");
        const got = sorted({
          stdout: out.map((o) => o.replace(home, "<home>")),
          requests: stub.calls
            .filter((c) => c.path === "/v1/messages")
            .map((c) => JSON.parse(c.body)),
          questions: json(join(home, "questions.json")),
          notes,
          noteBodies: notes.map((x) => text(join(home, "notes", `${x.id}.md`))),
          walk: json(join(home, "walk.json")),
          budget: json(join(home, "budget.json")),
          bridges: json(join(home, "bridges.json")),
          proposals: json(join(home, "proposals.json")),
          self: text(join(home, "self.md")),
          diary: existsSync(diaryDir)
            ? readdirSync(diaryDir)
                .sort()
                .map((f) => text(join(diaryDir, f)))
            : [],
          log: jsonl(join(home, "log.jsonl")),
        });
        const actual = normalize(JSON.stringify(got, null, 1));
        if (process.env.ASHI_E2E_UPDATE) {
          mkdirSync(dirname(GOLDEN), { recursive: true });
          writeFileSync(GOLDEN, `${actual}\n`);
        }
        expect(actual).toBe(readFileSync(GOLDEN, "utf8").trimEnd());
      } finally {
        stub.stop();
      }
    },
    120_000,
  );
});
