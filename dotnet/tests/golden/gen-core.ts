// 土台 (設定の丸め・設定の画面のフォーム・セッションの Cookie) の golden を Bun 版から書き出す。
// C# のテスト (ConfigTests・AuthTests) が同じ入力から同じ出力になるかを比べる。
//   bun dotnet/tests/golden/gen-core.ts && bun fmt dotnet   (リポジトリの直下で)
import { mkdirSync, writeFileSync } from "node:fs";

import {
  applySettingsForm,
  DEFAULT_CONFIG,
  normalizeConfig,
} from "../../../src/lib/server/ashi/config.ts";

process.env.SESSION_SECRET = "golden-secret-0123456789abcdef-0123456789";
const { seal, sessionToken } = await import("../../../src/lib/server/auth.ts");

const out = new URL("../Ashi.Tests/golden/core/", import.meta.url);
mkdirSync(out, { recursive: true });
const write = (name: string, v: unknown) =>
  writeFileSync(new URL(name, out), `${JSON.stringify(v, null, "\t")}\n`);

const inputs: unknown[] = [
  null,
  {},
  DEFAULT_CONFIG,
  { head: "claude-code", model: "", effort: "nope", maxStepsPerDay: 2.5 },
  { maxStepsPerDay: "7", budget: { dailyUsd: 3, stepUsd: 10 } },
  { budget: { dailyUsd: -1 }, sleep: { minMinutes: 600, maxMinutes: 5 } },
  { sleep: { minMinutes: 0.5 }, themeWindow: 1e9, verifyBatch: 3.5 },
  { detourRate: 1.5, ownerShare: -0.2, feedMinHours: Number.NaN },
  {
    feeds: [
      { kind: "rss", target: "https://a.example/feed" },
      { kind: "rss", target: "https://a.example/feed" },
      { id: "g", kind: "github", target: "danything", title: "GH" },
      { kind: "mastodon", target: "x" },
      { kind: "x", target: "" },
      null,
      { id: "f", kind: "forgejo", target: "doa", title: 3 },
    ],
  },
  {
    feeds: "nope",
    news: { feeds: ["https://n.example", "ftp://x", 3, "http://m"] },
  },
  { news: { enabled: false, everyHours: 0, keepDays: 99 } },
  {
    x: {
      enabled: true,
      dailyUsd: 1000,
      maxPostsPerDay: 0.4,
      mentionsEveryMinutes: 1,
    },
  },
  { stranger: { enabled: false, model: "gpt-5", turns: 9 } },
  { stranger: { model: "claude-sonnet-5" } },
  { ownerCorrections: "first", selfBlindEvery: 0, maxNewQuestions: 30 },
  { allowWeb: "yes", fetch: { maxBytes: 10, timeoutMs: 1e9 } },
  {
    maxOpenQuestions: 0.5,
    maxToolRounds: -3,
    reflectEvery: 2.4999,
    profileEvery: 2.5,
  },
  { unknownField: 1, budget: { extra: true } },
];
write(
  "normalize.json",
  inputs.map((input) => ({ input, output: normalizeConfig(input) })),
);

// フォームは [名前, 値] の組 (同じ名前を並べられる)
const forms: [string, string][][] = [
  [],
  [
    ["head", "claude-code"],
    ["model", " claude-haiku-5-5 "],
    ["effort", "low"],
    ["maxStepsPerDay", "12"],
    ["budget.dailyUsd", "2"],
    ["budget.stepUsd", "5"],
    ["maxToolRounds", ""],
    ["verifyBatch", "abc"],
  ],
  [
    ["stranger.enabled:shown", "1"],
    ["x.enabled:shown", "1"],
    ["x.enabled", "on"],
    ["x.dailyUsd", "1.5"],
    ["x.maxPostsPerDay", "3.6"],
    ["stranger.turns", "2"],
    ["stranger.model", "claude-opus-5-5"],
  ],
  [
    ["maxStepsPerDay", " 12 "],
    ["maxToolRounds", "0x1F"],
    ["budget.dailyUsd", "1e1"],
    ["budget.stepUsd", "Infinity"],
    ["verifyBatch", "2.5"],
    ["x.maxPostsPerDay", "-0.5"],
  ],
  [
    ["feeds:shown", "1"],
    ["feed.id", ""],
    ["feed.kind", "rss"],
    ["feed.target", "https://a.example/rss"],
    ["feed.title", ""],
    ["feed.id", "keep"],
    ["feed.kind", "github"],
    ["feed.target", "danything"],
    ["feed.title", "GitHub"],
    ["feed.id", "gone"],
    ["feed.kind", "rss"],
    ["feed.target", "https://gone.example"],
    ["feed.title", ""],
    ["feed.id", ""],
    ["feed.kind", "bad"],
    ["feed.target", "x"],
    ["feed.title", ""],
    ["feed.remove", "2"],
  ],
];
write(
  "settings-form.json",
  forms.map((pairs) => {
    const fd = new FormData();
    for (const [k, v] of pairs) fd.append(k, v);
    return { pairs, output: applySettingsForm(DEFAULT_CONFIG, fd) };
  }),
);

const user = { sub: "user-1", name: "持ち主", email: null };
write("seal.json", {
  secret: process.env.SESSION_SECRET,
  values: [{ a: 1 }, { s: '日本語 & <tag> "q"' }, user].map((value) => ({
    value,
    token: seal(value),
  })),
  session: {
    user,
    now: 1_700_000_000_000,
    token: sessionToken(user, 1_700_000_000_000).token,
  },
});

// 状態ディレクトリを作ったときのファイル (問いの ID と時刻は C# 側で揃えてから比べる)
const { Store } = await import("../../../src/lib/server/ashi/state.ts");
const { mkdtempSync, readdirSync, readFileSync, statSync } =
  await import("node:fs");
const { join } = await import("node:path");
const { tmpdir } = await import("node:os");
const home = mkdtempSync(join(tmpdir(), "ashi-golden-"));
const store = new Store(home);
store.init(["最初の問い"]);
const files: Record<string, string | null> = {};
const walkDir = (rel: string) => {
  for (const name of readdirSync(join(home, rel)).sort()) {
    const r = rel ? `${rel}/${name}` : name;
    if (statSync(join(home, r)).isDirectory()) {
      files[`${r}/`] = null;
      walkDir(r);
    } else files[r] = readFileSync(join(home, r), "utf8");
  }
};
walkDir("");
write("init.json", files);
